using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run5.Inv;

namespace Wrenchwell.Tests.Integration.Run5;

/// <summary>
/// Run 5 R2a, Parts to review (INV-17; r2_design.md section 4, A1): a non-catalogue line enters the queue; link, create-part and dismiss decide it
/// (each writes its own event AND inventory.review.decided); dismiss needs a reason; a decision on a sealed (closed) order's line is a
/// part_line_review correction row and the line is untouched; on a critical asset the person who entered the line cannot decide it (409
/// approval_by_requester). Assumption Q11 (R5R2Support). Red until R2a exists.
/// </summary>
public sealed class R2ReviewTests(TestDatabase fx)
{
    private Task<Wo> WAsync() => WoAsync(fx, "review");

    private static bool InQueue(JsonObject[] rows, Guid line) => rows.Any(r => S(r, "lineId") == line.ToString());


    private static Task<JsonObject[]> QueueAsync(ApiClient c, string state = "open") => ReviewAsync(c, state);

    [Fact] // INV-17-AC1: a technician adds "Teflon tape, 1/2 in" (not in the catalogue): the line is flagged for review, no reservation or ledger row exists, partline.added is audited and the line is in the open queue once
    public async Task INV17_AC1_GivenNonCatalogueLine_WhenAdded_ThenFlaggedAndQueuedOnce()
    {
        var w = await WAsync();
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r5rev", w.I.SiteA);
        var wo = await R5aQa.InProgressAsync(fx, w.X, tec);
        var seq = await MaxSeqAsync(fx, w.Org);

        var line = await TextLineAsync(tec.Client, wo);

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal("true|true", S(row, "non_catalogue") + "|" + S(row, "review_flag"));
        Assert.Null(S(row, "part_id"));
        Assert.Equal(0L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.stock_reservation WHERE work_order_part_line_id = @l", ("l", line)));
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, LineAdded, seq));
        Assert.Single(await QueueAsync(w.Admin), r => S(r, "lineId") == line.ToString());
    }

    [Fact] // INV-17-AC2 / A1: linking a queue row to an existing part sets part_id and review_state linked on the open order's line, posts no issue, leaves the open queue for the decided list; review.linked and review.decided audited; a part not suitable for the line's asset class is refused (422) and the line is unchanged
    public async Task INV17_AC2_GivenQueueRow_WhenLinked_ThenPartSetDecidedAndAudited()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var line = await TextLineAsync(w.Admin, wo, "PTFE tape 12 mm (synthetic)");
        var part = await PartAsync(w.I);
        var unsuitable = await PartAsync(w.I);
        await OkAsync(await SetSuitabilityAsync(w.Admin, unsuitable, w.X.S.PumpClass, false), "not for pumps");

        await RefusedAsync(await ReviewLinkAsync(w.Admin, line, unsuitable), 422, "part_not_suitable_for_class", "unsuitable link");
        Assert.Null(S(await LineRowAsync(fx, w.Org, line), "part_id"));

        var seq = await MaxSeqAsync(fx, w.Org);
        await OkAsync(await ReviewLinkAsync(w.Admin, line, part), "link");

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(part.ToString(), S(row, "part_id"));
        Assert.Equal("linked", S(row, "review_state"));
        Assert.Equal(0L, await OrderLedgerAsync(fx, w.Org, wo));
        Assert.False(InQueue(await QueueAsync(w.Admin), line));
        Assert.True(InQueue(await QueueAsync(w.Admin, "decided"), line));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewLinked, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewDecided, seq));
    }

    [Fact] // INV-17-AC3: create-part from a queue row creates the part (unique number) and links the line; review.created and review.decided audited; a duplicate part number is refused and nothing more is created
    public async Task INV17_AC3_GivenQueueRow_WhenPartCreated_ThenPartLinkedAndDuplicateRefused()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var line = await TextLineAsync(w.Admin, wo, "Hydraulic hose 3/8 x 24 (synthetic)");
        var other = await TextLineAsync(w.Admin, wo, "Hydraulic hose 3/8 x 36 (synthetic)");
        var number = Unique("HOSE");
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await ReviewCreatePartAsync(w.Admin, line, PartBody(w.I.Each, number, "Hydraulic hose 3/8 x 24")), "create part");

        var created = await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.part WHERE part_number = @n", ("n", number)));
        Assert.NotEqual(Guid.Empty, created);
        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal(created.ToString(), S(row, "part_id"));
        Assert.Equal("created", S(row, "review_state"));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewCreated, seq));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewDecided, seq));

        var dup = await ReviewCreatePartAsync(w.Admin, other, PartBody(w.I.Each, number, "Hydraulic hose 3/8 x 36"));
        Assert.True((int)dup.StatusCode is 409 or 422, $"duplicate part number refused: {(int)dup.StatusCode}");
        Assert.Equal(1L, await fx.CountAsync(w.Org, "SELECT count(*) FROM app.part WHERE part_number = @n", ("n", number)));
        Assert.Null(S(await LineRowAsync(fx, w.Org, other), "part_id"));
    }

    [Fact] // INV-17-AC4: dismiss without a reason (missing or whitespace) is 422 reason_required; with a reason the line stays non-catalogue, review_state dismissed, leaves the queue; review.dismissed (with the reason) and review.decided audited
    public async Task INV17_AC4_GivenQueueRow_WhenDismissed_ThenReasonRequiredAndDecided()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w);
        var line = await TextLineAsync(w.Admin, wo, "Shop rag, one bag (synthetic)");

        await RefusedAsync(await ReviewDismissAsync(w.Admin, line, null), 422, "reason_required", "no reason");
        await RefusedAsync(await ReviewDismissAsync(w.Admin, line, "   "), 422, "reason_required", "whitespace reason");
        Assert.True(InQueue(await QueueAsync(w.Admin), line));

        var seq = await MaxSeqAsync(fx, w.Org);
        await OkAsync(await ReviewDismissAsync(w.Admin, line, "Consumable, not stocked (QA)"), "dismiss");

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Equal("dismissed", S(row, "review_state"));
        Assert.Null(S(row, "part_id"));
        Assert.Equal("true", S(row, "non_catalogue"));
        Assert.False(InQueue(await QueueAsync(w.Admin), line));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewDismissed, seq));
        Assert.Contains("Consumable, not stocked", await AuditTextSinceAsync(fx, w.Org, ReviewDismissed, seq), StringComparison.Ordinal);
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewDecided, seq));
    }

    [Fact] // INV-17-AC9 / A1: linking the text line of a CLOSED order writes one part_line_review row (outcome linked, the part, the decider) and the queue entry resolves, while the sealed line's description, quantity, part_id and review_state are unchanged
    public async Task INV17_AC9_GivenSealedOrderLine_WhenLinked_ThenCorrectionRowAndLineUnchanged()
    {
        var w = await WAsync();
        Guid line = default;
        await ClosedOrderAsync(fx, w, async o => line = await TextLineAsync(w.Admin, o, "Bearing grease 400 g (synthetic)", 2m));
        var before = await LineRowAsync(fx, w.Org, line);
        var part = await PartAsync(w.I);
        var seq = await MaxSeqAsync(fx, w.Org);

        await OkAsync(await ReviewLinkAsync(w.Admin, line, part), "link a sealed line");

        Assert.Equal($"linked|{part}|{w.X.O.Org.AdminId}", await fx.AsAppAsync(w.Org, c => Sql.ScalarAsync<string>(c,
            "SELECT outcome || '|' || part_id || '|' || decided_by FROM app.part_line_review WHERE work_order_part_line_id = @l", ("l", line))));
        var after = await LineRowAsync(fx, w.Org, line);
        foreach (var col in new[] { "description", "quantity", "part_id", "review_state", "unit_cost_usd", "row_version" })
            Assert.True(S(before, col) == S(after, col), $"sealed line column {col} unchanged: {S(before, col)} -> {S(after, col)}");
        Assert.False(InQueue(await QueueAsync(w.Admin), line));
        Assert.Equal(1L, await AuditSinceAsync(fx, w.Org, ReviewDecided, seq));
    }

    [Fact] // INV-17-AC8 / section 4: on a safety-critical asset's order the administrator who entered the line cannot decide it (409 approval_by_requester, nothing recorded); the second administrator can
    public async Task INV17_AC8_GivenCriticalAssetLine_WhenRequesterDecides_Then409ApprovalByRequester()
    {
        var w = await WAsync();
        var wo = await OrderAsync(fx, w, assets: [w.X.SafetyAsset], title: "Boiler feed pump seal (R5 R2)");
        var line = await TextLineAsync(w.Admin, wo, "Relief valve spring (synthetic)");

        await RefusedAsync(await ReviewDismissAsync(w.Admin, line, "Not needed (QA)"), 409, "approval_by_requester", "requester decides");
        Assert.NotEqual("dismissed", S(await LineRowAsync(fx, w.Org, line), "review_state"));
        Assert.True(InQueue(await QueueAsync(w.Admin), line));

        await OkAsync(await ReviewDismissAsync(w.I.Admin2, line, "Spring replaced from the safety kit (QA)"), "another person decides");
        Assert.Equal("dismissed", S(await LineRowAsync(fx, w.Org, line), "review_state"));
    }

    [Fact] // INV-17-AC10: a technician (no inventory.edit) cannot link, dismiss or create (403); organization B linking A's line answers 404 with the body of a missing line; unauthenticated 401; the line is unchanged
    public async Task INV17_AC10_GivenNoRightOrOtherOrg_WhenDeciding_ThenRefused()
    {
        var w = await WAsync();
        var tec = await R3bQa.UserAsync(fx, w.X, "TEC", "r5revn", w.I.SiteA);
        var wo = await R5aQa.InProgressAsync(fx, w.X, tec);
        var line = await TextLineAsync(tec.Client, wo, "Cable ties, 200 mm (synthetic)");
        var part = await PartAsync(w.I);

        await StatusAsync(await ReviewLinkAsync(tec.Client, line, part), HttpStatusCode.Forbidden, "technician link");
        await StatusAsync(await ReviewDismissAsync(tec.Client, line, "No"), HttpStatusCode.Forbidden, "technician dismiss");
        await StatusAsync(await ReviewCreatePartAsync(tec.Client, line, PartBody(w.I.Each)), HttpStatusCode.Forbidden, "technician create");

        var b = await WoAsync(fx, "review-other");
        var bPart = await PartAsync(b.I);
        Assert.Equal(await NotFoundBodyAsync(await ReviewLinkAsync(b.Admin, Guid.CreateVersion7(), bPart), "B missing line"),
            await NotFoundBodyAsync(await ReviewLinkAsync(b.Admin, line, bPart), "B links A's line"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await ReviewLinkAsync(new ApiClient(fx.Api), line, part)).StatusCode);
        Assert.DoesNotContain(await ReviewAsync(b.Admin), r => S(r, "lineId") == line.ToString());

        var row = await LineRowAsync(fx, w.Org, line);
        Assert.Null(S(row, "part_id"));
        Assert.True(InQueue(await QueueAsync(w.Admin), line));
    }
}
