using System.Net.Http.Headers;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// Run 8 wiring round W3b, ruling K8-92 (3): a request that is closed (withdrawn, declined, duplicate, spam) or converted takes no new
/// staff photo - POST /api/v1/requests/{id}/attachments answers 409 request_closed and stores nothing (a decided request is not reopened
/// by an attachment). Written red first by the implementer, before the route existed.
/// </summary>
public sealed class W3bRequestClosedTests(TestDatabase fx)
{
    private const string Requests = "/api/v1/requests";

    [Fact] // K8-92 (3): the author withdraws the request, then a photo is refused 409 request_closed, nothing stored, nothing audited
    public async Task W3b_K892_GivenWithdrawnRequest_WhenAuthorPostsPhoto_Then409RequestClosedAndNothingStored()
    {
        var x = await RqQa.SetupAsync(fx, "w3b-req-closed");
        var tec = await R3bQa.UserAsync(fx, x.W, "TEC", "w3bclosed", x.Site);
        var rq = WoQa.Id(await RqQa.StaffCreateOkAsync(tec.Client, RqQa.StaffRequest(x, description: $"W3b closed probe {Guid.NewGuid():N}"[..30])));
        await Tq.ActOkAsync(tec.Client, rq, "withdraw");

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Images.Jpeg(withExif: false));
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "photo.jpg");
        form.Add(new StringContent(Guid.CreateVersion7().ToString()), "clientFileId");
        await WoQa.RefusedAsync(await tec.Client.PostAsync($"{Requests}/{rq}/attachments", form), System.Net.HttpStatusCode.Conflict, "request_closed",
            "a photo on a withdrawn request");

        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM app.request_attachment WHERE request_id = @r", ("r", rq)));
        Assert.Equal(0L, await fx.CountAsync(x.Org, "SELECT count(*) FROM audit.audit_event WHERE action = 'requests.attachment.added' AND new_value->>'request_id' = @r",
            ("r", rq.ToString())));
    }
}
