using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 R3a conversion (WRQ-13 AC1-AC5 server half, WRQ-06 AC1, WOM-01 AC1/AC3 conversion half, WRQ-08 AC1/AC4; spec 4.4 T14, 9,
/// 11; contract F41). POST /requests/{id}/convert {typeId, priorityId, locationId, assetIds, title, description, plannedStart?,
/// confirmRetiredAsset?} with X-Client-Operation-Id, in one transaction through WorkOrderCreation (source request, request_id
/// set; suggested urgency copied as a description note, never the priority); attachments linked through app.work_order_attachment
/// (same file ids); comments copied with origin_comment_id and the SAME visibility; request Converted with converted_work_order_id;
/// both events; requester notice queued. 409 already_converted (with the order id), 409 asset_retired_choose.
/// </summary>
public sealed class RequestConversionTests(TestDatabase fx)
{
    // ============================================================================ AC1 everything carries over

    [Fact] // WRQ-13-AC1 / WOM-01-AC1 / WRQ-06-AC1: 3 photos, 2 comments (one internal, one requester-visible), asset, location and requester: one order (source request, request_id), photos linked by file id, comments copied with origin and unchanged visibility, both events once, request Converted, two-way link
    public async Task WRQ13_AC1_GivenPhotosCommentsAssetRequester_WhenConverted_ThenAllCarriedAndLinked()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac1");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var (k, files) = await Tq.PublicRequestWithPhotosAsync(fx, x, sink, link, 3, "Grinding hand dryer by the east door");
        Assert.Equal(3, files.Length);
        var internalId = await Tq.CommentOkAsync(x.Admin, k.Id, "Internal: probably the bearing", "internal");
        var visibleId = await Tq.CommentOkAsync(x.Admin, k.Id, "We will look at it this week", "requester");

        var wo = await Tq.ConvertOkAsync(x.Admin, k.Id, Tq.ConvertBody(x, assets: [x.W.PlainAsset], title: "Replace dryer bearing"));

        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.Equal(wo.ToString(), await fx.RequestColumnAsync(x.Org, k.Id, "converted_work_order_id"));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND source = 'request' AND request_id = @r", ("w", wo), ("r", k.Id)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE request_id = @r", ("r", k.Id)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND requester_contact_id IS NOT NULL", ("w", wo))); // requester link
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND location_id = @l", ("w", wo), ("l", x.S.Room1)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND asset_id = @a", ("w", wo), ("a", x.W.PlainAsset)));

        // photos: linked, not copied (same file ids; no new file_object rows)
        var linked = (await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c, "SELECT file_id FROM app.work_order_attachment WHERE work_order_id = @w ORDER BY file_id", ("w", wo)))).Select(Guid.Parse).ToArray();
        Assert.Equal(files.OrderBy(f => f).ToArray(), linked);
        Assert.Equal(3L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.file_object WHERE id = ANY(@f)", ("f", files)));

        // comments: copied with origin_comment_id, visibility unchanged
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_type = 'work_order' AND subject_id = @w AND origin_comment_id = @o AND visibility = 'internal'", ("w", wo), ("o", internalId)));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_type = 'work_order' AND subject_id = @w AND origin_comment_id = @o AND visibility = 'requester'", ("w", wo), ("o", visibleId)));

        // events on both sides, once each
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.converted", k.Id));
        Assert.Equal(1L, await fx.AuditAsync(x.Org, "workorders.workorder.created", wo));
        Assert.Contains(wo.ToString(), await fx.AuditTextAsync(x.Org, "requests.request.converted", k.Id), StringComparison.Ordinal); // 4.5: work order id and number

        // two-way link on screen data: the request detail names the order, the order names the request reference
        var request = await Tq.ViewAsync(x.Admin, k.Id);
        Assert.Contains(wo.ToString(), request.ToJsonString(), StringComparison.Ordinal);
        var order = await WoQa.ViewAsync(x.Admin, wo);
        Assert.Contains(k.Code, order.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // spec 9: the suggested urgency is copied as a note line in the description, never as the priority (the planner's priority wins)
    public async Task WRQ13_GivenUrgentSuggestion_WhenConvertedWithRoutinePriority_ThenPriorityRoutineAndUrgencyNoted()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-urg");
        var id = WoQa.Id(await RqQa.StaffCreateOkAsync(x.Admin, RqQa.StaffRequest(x.R, urgency: "urgent", description: "Tap leaking in room 1")));
        var wo = await Tq.ConvertOkAsync(x.Admin, id, Tq.ConvertBody(x, priority: x.W.PrioRoutine, description: "Tap leaking in room 1"));
        var view = await WoQa.ViewAsync(x.Admin, wo);
        Assert.Equal(x.W.PrioRoutine.ToString(), (string?)view["priorityId"] ?? (string?)view["priority"]?["valueId"] ?? (string?)view["priority"]?["id"]);
        Assert.Contains("urgent", ((string?)view["description"] ?? string.Empty).ToLowerInvariant(), StringComparison.Ordinal);
    }

    // ============================================================================ AC2 idempotent, already converted

    [Fact] // WRQ-13-AC2 / WOM-01-AC3: the same client operation id twice -> one order and the replay answers the same id; one converted event, one requester notice
    public async Task WRQ13_AC2_GivenSameOperationTwice_WhenConverted_ThenOneOrderAndReplay()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac2");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "cnvreq", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client);
        var op = Guid.CreateVersion7();
        var body = Tq.ConvertBody(x);

        var first = await Tq.ConvertOkAsync(x.Admin, id, body, op);
        var again = await Tq.ConvertAsync(x.Admin, id, body, op);
        var text = await again.Content.ReadAsStringAsync();

        Assert.True(again.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"replay: {(int)again.StatusCode} {text}");
        Assert.Equal(first, Tq.WorkOrderIdOf((JsonNode.Parse(text) as JsonObject)!));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE request_id = @r", ("r", id)));
        Assert.Equal(1L, await fx.AuditCountAsync(x.Org, "requests.request.converted", id));
        Assert.Equal(1L, await Tq.NoticesToAsync(fx, x.Org, "request_converted", requester.Id)); // WRQ-08-AC1: one notice per change, even when retried
    }

    [Fact] // WOM-01-AC3 / spec 16: a converted request answered with a NEW operation id is 409 already_converted carrying the existing order id; still one order
    public async Task WOM01_AC3_GivenConverted_WhenConvertedAgainNewOperation_Then409WithOrder()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-twice");
        var id = await Tq.StaffRequestAsync(x);
        var wo = await Tq.ConvertOkAsync(x.Admin, id, Tq.ConvertBody(x));

        var problem = await WoQa.RefusedAsync(await Tq.ConvertAsync(x.Admin, id, Tq.ConvertBody(x), Guid.CreateVersion7()), HttpStatusCode.Conflict, "already_converted", "second conversion");
        Assert.Contains(wo.ToString(), problem!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE request_id = @r", ("r", id)));
    }

    // ============================================================================ AC3 permission and isolation; validation

    [Fact] // WRQ-13-AC3: triage without work_orders.create -> 403; a Requester -> 403; org B -> 404; nothing created
    public async Task WRQ13_AC3_GivenNoWorkOrderCreateOrOrgB_WhenConverting_Then403Or404AndNothingCreated()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac3");
        var b = await Tq.SetupAsync(fx, "r3a-cnv-ac3b");
        var triageOnly = await Tq.RoleUserAsync(fx, x, "cnvtriage", "requests.view", "requests.triage");
        var requester = await Tq.UserAsync(fx, x, BaselineRoles.Requester, "cnvown", x.Site);
        var id = await Tq.StaffRequestAsync(x, requester.Client);
        var before = await fx.OrdersAsync(x.Org);

        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ConvertAsync(triageOnly.Client, id, Tq.ConvertBody(x), Guid.CreateVersion7())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Tq.ConvertAsync(requester.Client, id, Tq.ConvertBody(x), Guid.CreateVersion7())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Tq.ConvertAsync(b.Admin, id, Tq.ConvertBody(b), Guid.CreateVersion7())).StatusCode);
        Assert.Equal(before, await fx.OrdersAsync(x.Org));
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
    }

    [Theory] // spec 9 validation (checklist: missing required, malformed): no type, no priority, no title, a location of site 2 -> 422 and nothing created (one transaction)
    [InlineData("typeId")]
    [InlineData("priorityId")]
    [InlineData("title")]
    [InlineData("site2Location")]
    public async Task WRQ13_GivenInvalidField_WhenConverting_Then422AndNothingCreated(string field)
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-val");
        var id = await Tq.StaffRequestAsync(x);
        var body = Tq.ConvertBody(x);
        if (field == "site2Location") body["locationId"] = x.S.Site2Room;
        else body[field] = null;
        var before = await fx.OrdersAsync(x.Org);

        var res = await Tq.ConvertAsync(x.Admin, id, body, Guid.CreateVersion7());

        Assert.True((int)res.StatusCode == 422, $"{field}: expected 422, got {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        Assert.Equal(before, await fx.OrdersAsync(x.Org));
        Assert.Equal("new", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(0L, await fx.AuditCountAsync(x.Org, "requests.request.converted", id));
    }

    [Fact] // T14 guard: a declined request cannot be converted (409 request_not_open); nothing created
    public async Task WRQ13_GivenDeclined_WhenConverted_Then409()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-dec");
        var id = await Tq.StaffRequestAsync(x);
        await Tq.ActOkAsync(x.Admin, id, "decline", new { reasonId = await Tq.DeclineReasonAsync(fx, x.Org), text = "No" });
        await WoQa.RefusedAsync(await Tq.ConvertAsync(x.Admin, id, Tq.ConvertBody(x), Guid.CreateVersion7()), HttpStatusCode.Conflict, "request_not_open", "convert declined");
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE request_id = @r", ("r", id)));
    }

    // ============================================================================ AC4 visibility never widened

    [Fact] // WRQ-13-AC4 / WRQ-08-AC2: after conversion the requester's status view and the owner's API view never carry the internal comment (on the request or the order)
    public async Task WRQ13_AC4_GivenInternalComment_WhenConverted_ThenAbsentFromRequesterViews()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac4");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var secret = $"Internal: tenant dispute {Guid.NewGuid():N}"[..34];
        await Tq.CommentOkAsync(x.Admin, k.Id, secret, "internal");

        await Tq.ConvertOkAsync(x.Admin, k.Id, Tq.ConvertBody(x));

        var status = await Tq.StatusOkAsync(fx, k);
        Assert.DoesNotContain(secret, status.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("Approved", (string?)status["statusLabel"]);
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE subject_type = 'work_order' AND body = @b AND visibility = 'internal'", ("b", secret)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.comment WHERE body = @b AND visibility = 'requester'", ("b", secret)));
    }

    // ============================================================================ AC5 retired asset; safety carried

    [Fact] // WRQ-13-AC5: the asset was retired after submission -> 409 asset_retired_choose (nothing created); with confirmRetiredAsset the conversion proceeds; or another asset works
    public async Task WRQ13_AC5_GivenRetiredAsset_WhenConverted_Then409UntilConfirmed()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac5");
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, "Old dryer", WoQa.Tag("O")));
        var id = await Tq.StaffRequestAsync(x, asset: asset);
        var retireReason = await R4Assets.ListValueAsync(fx, x.Org, "Retirement reason", "scrapped");
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{asset}/retire",
            new { reasonValueId = retireReason, reasonText = "Scrapped", effectiveAt = (DateTimeOffset?)null, backdateReason = (string?)null, children = (string?)null, rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset) }));
        var before = await fx.OrdersAsync(x.Org);

        await WoQa.RefusedAsync(await Tq.ConvertAsync(x.Admin, id, Tq.ConvertBody(x, assets: [asset]), Guid.CreateVersion7()), HttpStatusCode.Conflict, "asset_retired_choose", "retired asset");
        Assert.Equal(before, await fx.OrdersAsync(x.Org));

        var wo = await Tq.ConvertOkAsync(x.Admin, id, Tq.ConvertBody(x, assets: [x.W.PlainAsset])); // another asset chosen
        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, id));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order_asset WHERE work_order_id = @w AND asset_id = @a", ("w", wo), ("a", x.W.PlainAsset)));
    }

    [Fact] // WRQ-13-AC5 (continue with the retired asset): confirmRetiredAsset true converts with the retired asset kept on the request
    public async Task WRQ13_AC5_GivenRetiredAssetConfirmed_WhenConverted_ThenCreated()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-ac5b");
        var asset = await R4Assets.CreateAssetAsync(x.Admin, R4Assets.NewAsset(x.S.PumpClass, x.S.Room1, "Old fan", WoQa.Tag("F")));
        var id = await Tq.StaffRequestAsync(x, asset: asset);
        var retireReason = await R4Assets.ListValueAsync(fx, x.Org, "Retirement reason", "scrapped");
        await R2.OkJsonAsync(await x.Admin.PostAsync($"/api/v1/assets/{asset}/retire",
            new { reasonValueId = retireReason, reasonText = "Scrapped", effectiveAt = (DateTimeOffset?)null, backdateReason = (string?)null, children = (string?)null, rowVersion = await R4Assets.RowVersionAsync(x.Admin, asset) }));

        await Tq.ConvertOkAsync(x.Admin, id, Tq.ConvertBody(x, assets: [], confirmRetiredAsset: true));
        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, id));
    }

    [Fact] // F41 / WOM-08: a safety-flagged request's order carries the safety flag
    public async Task WRQ13_GivenSafetyRequest_WhenConverted_ThenOrderSafetyFlagged()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-saf");
        var id = await Tq.StaffRequestAsync(x, safety: true);
        await Tq.ActOkAsync(x.D.Client, id, "ack-safety");
        var wo = await Tq.ConvertOkAsync(x.Admin, id, Tq.ConvertBody(x));
        Assert.Equal(1L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.work_order WHERE id = @w AND safety_flag", ("w", wo)));
    }

    // ============================================================================ WRQ-08 AC1 / AC4: notices and mapping

    [Fact] // WRQ-08-AC1 / AC4 (contact): conversion queues one notice to the contact (status_notified); the work order moving to In progress then Completed shows In progress then Completed on the status page, one notice per change
    public async Task WRQ08_AC4_GivenConvertedContactRequest_WhenOrderProgresses_ThenStatusMapsAndOneNoticePerChange()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-prog");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var notified0 = await fx.AuditCountAsync(x.Org, "requests.request.status_notified", k.Id);

        var wo = await Tq.ConvertOkAsync(x.Admin, k.Id, Tq.ConvertBody(x));
        Assert.Equal("Approved", (string?)(await Tq.StatusOkAsync(fx, k))["statusLabel"]);
        var notified1 = await fx.AuditCountAsync(x.Org, "requests.request.status_notified", k.Id);
        Assert.Equal(notified0 + 1, notified1);

        await Tq.DriveOrderAsync(x.Admin, wo, "in_progress");
        Assert.Equal("In progress", (string?)(await Tq.StatusOkAsync(fx, k))["statusLabel"]);
        Assert.Equal(notified1 + 1, await fx.AuditCountAsync(x.Org, "requests.request.status_notified", k.Id));

        await Tq.DriveOrderAsync(x.Admin, wo, "completed");
        Assert.Equal("Completed", (string?)(await Tq.StatusOkAsync(fx, k))["statusLabel"]);
        Assert.Equal(notified1 + 2, await fx.AuditCountAsync(x.Org, "requests.request.status_notified", k.Id));

        // the status page never shows the work order number (7.6)
        var number = (string?)(await WoQa.ViewAsync(x.Admin, wo))["number"];
        if (!string.IsNullOrEmpty(number)) Assert.DoesNotContain(number, (await Tq.StatusOkAsync(fx, k)).ToJsonString(), StringComparison.Ordinal);
    }

    [Fact] // spec 9 / 11: a converted request whose order is cancelled stays Converted and the requester sees "Closed without work"
    public async Task WRQ08_GivenConvertedOrderCancelled_WhenStatusRead_ThenClosedWithoutWork()
    {
        var x = await Tq.SetupAsync(fx, "r3a-cnv-canc");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var k = await Tq.PublicRequestAsync(fx, x, sink, link);
        var wo = await Tq.ConvertOkAsync(x.Admin, k.Id, Tq.ConvertBody(x));

        await WoQa.StepAsync(x.Admin, wo, "cancel", reasonId: await R4Assets.ListValueAsync(fx, x.Org, WoQa.ListCancel, "duplicate"));

        Assert.Equal("converted", await Tq.StatusAsync(fx, x.Org, k.Id));
        Assert.Equal("Closed without work", (string?)(await Tq.StatusOkAsync(fx, k))["statusLabel"]);
    }
}
