using System.Net;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;
using static Wrenchwell.Tests.Integration.Run3.R5bQa;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 register K8-80(b): CommentService.PostAsync replays an existing comment by its client id (req.Id) WITHOUT comparing the
/// body, so the same client id with a DIFFERENT body answers 200 Idempotent-Replayed and the new text is silently dropped.
/// Spec 2.5 (the client-id idiom of MeterReadingService MR8-10, WorkOrderCoreTests / WorkOrderIdempotencyTests MOB-08-AC2, and the
/// ClientOperationMiddleware header): the same client id with the same payload replays the original; the same id with a
/// different payload is refused 422 with the stable code client_id_conflict and nothing changes. The MOB-08 409 "already used"
/// for the same id on another subject or by another author stays as it is.
/// Facts 2 and 3 are RED until the fix; facts 1 and 4 are controls (green today).
/// </summary>
public sealed class R5bCommentClientIdTests(TestDatabase fx)
{
    private const string ClientIdConflict = "client_id_conflict"; // the meter / work-order client-id refusal code (spec 2.5)

    [Fact] // control: same client id, same body -> the replay answers the original (200 + Idempotent-Replayed); one comment, one posted audit
    public async Task K880b_GivenSameClientIdSameBody_WhenPostedTwice_ThenReplayedAndOneComment()
    {
        var x = await WoQa.SetupAsync(fx, "k880b-same");
        var wo = await OrderAsync(fx, x);
        var id = Guid.CreateVersion7();

        var first = await PostWoAsync(x.Admin, wo, "Pump seal checked", id: id);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await PostWoAsync(x.Admin, wo, "Pump seal checked", id: id);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(again.Headers.TryGetValues("Idempotent-Replayed", out var h) && h.Contains("true"), "the replay carries Idempotent-Replayed: true");
        Assert.Equal(id, WoQa.Id(await CreatedAsync(again, "replay")));

        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal("Pump seal checked", (await RowPartsAsync(fx, x.Org, id))[0]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
    }

    [Fact] // K8-80b RED today: same client id, different body -> 422 client_id_conflict; the stored comment keeps the FIRST body; exactly one comment
    public async Task K880b_GivenSameClientIdDifferentBody_WhenPosted_Then422AndFirstBodyKept()
    {
        var x = await WoQa.SetupAsync(fx, "k880b-diff");
        var wo = await OrderAsync(fx, x);
        var id = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Created, (await PostWoAsync(x.Admin, wo, "First text", id: id)).StatusCode);
        var rowBefore = await RowAsync(fx, x.Org, id);

        var res = await PostWoAsync(x.Admin, wo, "Different text", id: id);

        await WoQa.RefusedAsync(res, (HttpStatusCode)422, ClientIdConflict, "same client id, different body");
        Assert.False(res.Headers.Contains("Idempotent-Replayed"), "a refused post is not a replay");
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(rowBefore, await RowAsync(fx, x.Org, id)); // body, status, visibility, edit count, row version all unchanged
        Assert.Equal("First text", (await RowPartsAsync(fx, x.Org, id))[0]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
    }

    [Fact] // K8-80b RED today, mobile bearer path: a NEW X-Client-Operation-Id (so the middleware does not replay) with the same client id and a different body -> 422 client_id_conflict
    public async Task K880b_GivenBearerNewOperationIdSameClientIdDifferentBody_WhenPosted_Then422AndFirstBodyKept()
    {
        var x = await WoQa.SetupAsync(fx, "k880b-mob");
        var u = await R8.EnrolledUserAsync(fx, x.Org, x.O.Org.Code, "k880b", WoQa.Roles("TEC"));
        var s = await R8.MobileSignInAsync(fx, x.O.Org.Code, u);
        var wo = await AssignedOrderAsync(fx, x, u.Id);
        var id = Guid.CreateVersion7();
        var path = $"/api/v1/work-orders/{wo}/comments";

        var first = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, path, new { id, body = "Offline note one", visibility = InternalVis },
            operationId: Guid.CreateVersion7().ToString());
        Assert.True(first.StatusCode == HttpStatusCode.Created, $"first bearer post: expected 201, got {(int)first.StatusCode}: {await first.Content.ReadAsStringAsync()}");

        var res = await R8.BearerAsync(fx, s.AccessToken, HttpMethod.Post, path, new { id, body = "Offline note two", visibility = InternalVis },
            operationId: Guid.CreateVersion7().ToString());

        await WoQa.RefusedAsync(res, (HttpStatusCode)422, ClientIdConflict, "bearer: new op id, same client id, different body");
        Assert.False(res.Headers.Contains("Idempotent-Replayed"), "a refused post is not a replay");
        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal("Offline note one", (await RowPartsAsync(fx, x.Org, id))[0]);
        Assert.Equal(1L, await AuditAsync(fx, x.Org, Posted, id));
    }

    [Fact] // control (MOB-08): the same client id by another author, or on another subject, keeps today's 409 "already used"; nothing is stored
    public async Task K880b_GivenSameClientIdOtherAuthorOrSubject_WhenPosted_Then409AlreadyUsed()
    {
        var x = await WoQa.SetupAsync(fx, "k880b-409");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "k880btec", x.O.Org.SiteId);
        var wo = await AssignedOrderAsync(fx, x, tec.Id);
        var other = await OrderAsync(fx, x, "Second order for the client id control");
        var id = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Created, (await PostWoAsync(x.Admin, wo, "Owner of the id", id: id)).StatusCode);

        var byOther = await PostWoAsync(tec.Client, wo, "Owner of the id", id: id);
        Assert.Equal(HttpStatusCode.Conflict, byOther.StatusCode);
        Assert.Contains("already used", await BodyAsync(byOther), StringComparison.Ordinal);

        var onOther = await PostWoAsync(x.Admin, other, "Owner of the id", id: id);
        Assert.Equal(HttpStatusCode.Conflict, onOther.StatusCode);
        Assert.Contains("already used", await BodyAsync(onOther), StringComparison.Ordinal);

        Assert.Equal(1L, await RowsOnAsync(fx, x.Org, wo));
        Assert.Equal(0L, await RowsOnAsync(fx, x.Org, other));
        Assert.Equal("Owner of the id", (await RowPartsAsync(fx, x.Org, id))[0]);
    }
}
