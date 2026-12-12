using System.Net;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run7;

/// <summary>
/// Run 7 round R2b, CO-R7-15 I-5 (request attachment download audited) and I-6 (pin; done in Run 4 CO-2).
/// I-5 seams assumed (entry): GET /requests/{id}/attachments/{attachmentId} (attachment id or file id); after the held-file check
/// it writes requests.attachment.downloaded (entity request_attachment, entity id = the attachment id) with request id, attachment
/// id, file id, size and site in the payload, the staff user as actor, never the file name. A held (not clean) file answers 404
/// and writes nothing; organization B gets 404 and no row in A.
/// I-6: Run 4 CarryOverR1Tests CO2_AC3 / CO2_AC4 already pin the kept mode and a coded refusal; this pin adds the exact code
/// wo_mode_set_at_start and the pre-start behaviour (a removed safety line still lowers the derived flag before work starts).
/// </summary>
public sealed class R2bAttachmentAuditTests(TestDatabase fx)
{
    private const string Downloaded = "requests.attachment.downloaded";

    private Task<long> DownloadRowsAsync(Guid org, Guid? attachment = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND (@x::uuid IS NULL OR entity_id = @x OR new_value::text LIKE '%' || @x::text || '%')",
            ("a", Downloaded), ("x", attachment));

    [Fact] // CO-R7-15-AC10 (I-5, red): a reviewer downloads a clean request attachment: the file is returned and one requests.attachment.downloaded row is written (request, attachment, file ids and size; no file name; actor the reviewer); a held attachment answers 404 and writes nothing; organization B gets 404 and no row appears in A
    public async Task CO_R7_15_AC10_GivenCleanAndHeldAttachments_WhenDownloaded_ThenCleanOneAuditedHeldAndOtherOrgNot()
    {
        var x = await Tq.SetupAsync(fx, "r7-2b-att-dl");
        var b = await Tq.SetupAsync(fx, "r7-2b-att-dl-b");
        await using var sink = new SmtpSink();
        var link = await Tq.OpenLinkAsync(x, sink);
        var (k, files) = await Tq.PublicRequestWithPhotosAsync(fx, x, sink, link, 2);
        Assert.Equal(2, files.Length);
        await fx.SuperExecWithoutTriggersAsync("UPDATE app.file_object SET scan_status = 'clean' WHERE id = @f", ("f", files[0]));
        var clean = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.request_attachment WHERE file_id = @f", ("f", files[0])));
        var held = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.request_attachment WHERE file_id = @f", ("f", files[1])));
        var size = await fx.AsAppAsync(x.Org, c => Sql.ScalarAsync<long>(c, "SELECT size_bytes FROM app.request_attachment WHERE id = @a", ("a", clean)));
        Assert.Equal(0L, await DownloadRowsAsync(x.Org));

        var res = await x.D.Client.GetAsync($"{Tq.Requests}/{k.Id}/attachments/{clean}");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"download of the clean attachment: {(int)res.StatusCode}");
        Assert.True((await res.Content.ReadAsByteArrayAsync()).Length > 0, "the file is returned");

        Assert.Equal(1L, await DownloadRowsAsync(x.Org, clean));
        var row = Assert.Single(await fx.AsAppAsync(x.Org, c => Sql.RowsAsync(c,
            "SELECT entity_type, entity_id::text, coalesce(actor_id::text, ''), new_value::text FROM audit.audit_event WHERE action = @a", ("a", Downloaded)))).Split('|', 4);
        Assert.Equal("request_attachment", row[0]);
        Assert.Equal(clean.ToString(), row[1]);
        Assert.Equal(x.D.Id.ToString(), row[2]);
        var payload = row[3];
        Assert.Contains(k.Id.ToString(), payload, StringComparison.Ordinal);
        Assert.Contains(files[0].ToString(), payload, StringComparison.Ordinal);
        Assert.Contains(size.ToString(System.Globalization.CultureInfo.InvariantCulture), payload, StringComparison.Ordinal);
        Assert.DoesNotContain("photo0", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".jpg", payload, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.NotFound, (await x.D.Client.GetAsync($"{Tq.Requests}/{k.Id}/attachments/{held}")).StatusCode);
        Assert.Equal(0L, await DownloadRowsAsync(x.Org, held));
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Tq.Requests}/{k.Id}/attachments/{clean}")).StatusCode);
        Assert.Equal(1L, await DownloadRowsAsync(x.Org));
        Assert.Equal(0L, await DownloadRowsAsync(b.Org));
    }

    [Fact] // CO-R7-15-AC11 (I-6 pin, passes today): before work starts a removed safety asset line lowers the derived flag; once started the flag is kept on removal and a direct lowering answers 409 wo_mode_set_at_start with the order unchanged
    public async Task CO_R7_15_AC11_GivenSafetyAssetLine_WhenRemovedBeforeAndAfterStart_ThenLoweredOnlyBeforeAndDirectLowering409()
    {
        const string Wo = "/api/v1/work-orders";
        var x = await WoQa.SetupAsync(fx, "r7-2b-i6-pin");
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "i6pin", x.O.Org.SiteId);
        var sup = await R3bQa.UserAsync(fx, x, "SUP", "i6sup", x.O.Org.SiteId);

        var before = await R6aQa.AssignedAsync(fx, x, tec, x.TypeRoutinePm, [x.PlainAsset, x.SafetyAsset]);
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, before))["safety_flag"]!, "control: the safety asset line flags the order");
        var line = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, before), x.SafetyAsset);
        await WoQa.OkAsync(await x.Admin.PostAsync($"{Wo}/{before}/assets/{line}/remove", new { reason = "Not part of this job" }), "remove before start");
        Assert.False((bool)(await R6aQa.OrderRowAsync(fx, x.Org, before))["safety_flag"]!, "before work starts the removal lowers the derived flag");

        var started = await R6aQa.SafetyInProgressAsync(fx, x, tec);
        var startedLine = R5aQa.LineOf(await WoQa.ViewAsync(x.Admin, started), x.SafetyAsset);
        await WoQa.OkAsync(await x.Admin.PostAsync($"{Wo}/{started}/assets/{startedLine}/remove", new { reason = "Wrong pump" }), "remove after start");
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, started))["safety_flag"]!, "the mode set at start is kept");

        var res = await sup.Client.PostAsync($"{Wo}/{started}/safety-flag", new { flag = false, reason = "Lower it", rowVersion = await R3bQa.RvAsync(sup.Client, started) });
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.Conflict, $"direct lowering: {(int)res.StatusCode} {text}");
        Assert.Equal("wo_mode_set_at_start", (string?)(JsonNode.Parse(text) as JsonObject)?["code"]);
        Assert.True((bool)(await R6aQa.OrderRowAsync(fx, x.Org, started))["safety_flag"]!);
    }
}
