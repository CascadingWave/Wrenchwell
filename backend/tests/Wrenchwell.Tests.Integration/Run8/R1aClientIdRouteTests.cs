using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;
using Wrenchwell.Tests.Integration.Run3;

namespace Wrenchwell.Tests.Integration.Run8;

/// <summary>
/// MR8-10 optional client-generated UUIDv7 `id` on time, part line, other cost, downtime, meter reading, signature and
/// attachment creates (G2, G10, D10, R8-13), plus MR8-09-AC3 (after the idempotency key is gone, the client id alone
/// prevents a duplicate). RED today: these routes ignore an unknown `id` field and generate their own, so a replay makes
/// a SECOND record. Each replay sends a DIFFERENT X-Client-Operation-Id on purpose, so the operation middleware cannot
/// mask the missing id support. Detector controls: the no-id sibling path must behave exactly as before (green today).
/// </summary>
public sealed class R1aClientIdRouteTests(TestDatabase fx)
{
    private static string Op() => Guid.CreateVersion7().ToString();

    private async Task<(WoQa.Ctx X, R3bQa.U Tec, Guid Wo)> OrderAsync(string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cid", x.O.Org.SiteId);
        var wo = await R5aQa.InProgressAsync(fx, x, tec, title: "Client id probe order");
        return (x, tec, wo);
    }

    private static async Task<(HttpStatusCode Status, string? Id, string Body)> PostAsync(ApiClient c, string path, object body, string? op = null)
    {
        using (ApiClient.FlowScope(ApiClient.Op(op ?? Op(), "X-Client-Operation-Id"))) // FX13b-7: never the shared Headers
        {
            var res = await c.PostAsync(path, body);
            var text = await res.Content.ReadAsStringAsync();
            string? id = null;
            // Developer adjustment (R1a): the readings route answers ReadingResult.readingId, not id
            if (JsonNode.Parse(text) is JsonObject o) id = (string?)(o["id"] ?? o["readingId"] ?? o["eventId"]);
            return (res.StatusCode, id, text);
        }
    }

    /// <summary>AC1 + AC2 + AC3 for one route: replay keeps one record, changed payload 422, non-v7 422, no-id sibling intact.</summary>
    private static async Task RouteContractAsync(ApiClient c, string path, Func<Guid?, object> bodyWithHours, Func<object> changedBody)
    {
        // detector control / AC3 sibling: no id behaves as today (server-made id)
        var sibling = await PostAsync(c, path, bodyWithHours(null));
        Assert.True(sibling.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"{path}: the no-id sibling path still works ({(int)sibling.Status}: {sibling.Body})");

        // AC1: same id + same payload, different operation ids -> one record, replay answers the SAME id
        var id = Guid.CreateVersion7();
        var first = await PostAsync(c, path, bodyWithHours(id));
        Assert.True(first.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"{path}: create with a client id ({(int)first.Status}: {first.Body})");
        Assert.Equal(id.ToString(), first.Id);
        var replay = await PostAsync(c, path, bodyWithHours(id));
        Assert.True(replay.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{path}: the replay is accepted ({(int)replay.Status})");
        Assert.Equal(first.Id, replay.Id); // not a second record

        // AC2: same id, different payload -> 422 and nothing changes
        var conflict = await PostAsync(c, path, changedBody());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, conflict.Status);

        // AC3 negative: a non-v7 id -> 422
        var v4 = await PostAsync(c, path, bodyWithHours(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, v4.Status);
    }

    [Fact] // MR8-10 time entry add
    public async Task MR810_AC1to3_GivenTimeRoute_WhenClientIdUsed_ThenReplaySafe()
    {
        var (_, tec, wo) = await OrderAsync("r8-cid-time");
        var at = DateTimeOffset.UtcNow;
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            return new { id, hours = 2.0m, occurredAt = at, note = "Client id time probe" };
        }

        await RouteContractAsync(tec.Client, $"/api/v1/work-orders/{wo}/time", Body,
            () => new { id = sharedId, hours = 3.5m, occurredAt = at, note = "Client id time probe" });

        // AC2 aftermath: the stored entry still reads 2.0
        var time = await R5aQa.TimeAsync(tec.Client, wo);
        var probe = R5aQa.Items(time["entries"] ?? time).Where(e => (string?)e["note"] == "Client id time probe").ToArray();
        Assert.All(probe, e => Assert.Equal(2.0m, (decimal)e["hours"]!));
    }

    [Fact] // MR8-10 part line add (Gwendolyn: never a double line) + cross-tenant AC4
    public async Task MR810_AC1to4_GivenPartLineRoute_WhenClientIdUsed_ThenReplaySafeAndTenantScoped()
    {
        var (x, tec, wo) = await OrderAsync("r8-cid-part");
        var marker = "Client id part probe " + Guid.NewGuid().ToString("N")[..6];
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            return new { id, description = marker, quantity = 1m, unit = "ea", nonCatalogue = true };
        }

        await RouteContractAsync(tec.Client, $"/api/v1/work-orders/{wo}/part-lines", Body,
            () => new { id = sharedId, description = marker, quantity = 5m, unit = "ea", nonCatalogue = true });

        var lines = R5aQa.Items(await R5aQa.OkNodeAsync(await tec.Client.GetAsync($"/api/v1/work-orders/{wo}/part-lines"), "part lines"));
        Assert.Single(lines, l => (string?)l["description"] == marker && (string?)l["id"] == sharedId!.Value.ToString());

        // AC4: organization B posting the same id gets its own row or a refusal, no signal about A, and A's record is not reachable from B
        var (xb, tecb, wob) = await OrderAsync("r8-cid-part-b");
        var bRes = await PostAsync(tecb.Client, $"/api/v1/work-orders/{wob}/part-lines",
            new { id = sharedId, description = marker + " B", quantity = 1m, unit = "ea", nonCatalogue = true });
        Assert.True(bRes.Status is HttpStatusCode.Created or HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity,
            $"B's use of the same id leaks nothing about A ({(int)bRes.Status})");
        Assert.DoesNotContain(marker + "\"", bRes.Body, StringComparison.Ordinal); // never A's record content
        Assert.Equal(HttpStatusCode.NotFound, (await tecb.Client.GetAsync($"/api/v1/work-orders/{wo}/part-lines")).StatusCode);
        _ = x;
        _ = xb;
    }

    [Fact] // MR8-10 other cost add
    public async Task MR810_AC1to3_GivenOtherCostRoute_WhenClientIdUsed_ThenReplaySafe()
    {
        var (x, tec, wo) = await OrderAsync("r8-cid-cost");
        var category = await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<Guid>(c, """
            SELECT v.id FROM app.config_list_value v JOIN app.config_list l ON l.org_id = v.org_id AND l.id = v.list_id
            WHERE l.name_normalized = @n ORDER BY v.code LIMIT 1
            """, ("n", R5aQa.OtherCostCategory.ToLowerInvariant())));
        var at = DateTimeOffset.UtcNow;
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            return new { id, description = "Client id cost probe", categoryId = category, amountUsd = 10m, occurredAt = at };
        }

        await RouteContractAsync(tec.Client, $"/api/v1/work-orders/{wo}/other-costs", Body,
            () => new { id = sharedId, description = "Client id cost probe", categoryId = category, amountUsd = 99m, occurredAt = at });
    }

    [Fact] // MR8-10 downtime
    public async Task MR810_AC1to3_GivenDowntimeRoute_WhenClientIdUsed_ThenReplaySafe()
    {
        var (x, tec, wo) = await OrderAsync("r8-cid-down");
        var reason = await R5aQa.ReasonAsync(fx, x.O.Org.OrgId);
        var at = DateTimeOffset.UtcNow;
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            // Developer adjustment (R1a): the no-id sibling already set the asset DOWN, so a second down=true is
            // refused as a state error; the id'd flow records the asset coming BACK (down=false), which stays valid
            return id is null
                ? new { id, assetId = x.PlainAsset, down = true, occurredAt = at, reasonId = reason }
                : (object)new { id, assetId = x.PlainAsset, down = false, occurredAt = at.AddMinutes(1) };
        }

        await RouteContractAsync(tec.Client, $"/api/v1/work-orders/{wo}/downtime", Body,
            () => new { id = sharedId, assetId = x.PlainAsset, down = false, occurredAt = at.AddHours(2) });
    }

    [Fact] // MR8-10 meter reading (SourceRef dedupe stays; the id is additive)
    public async Task MR810_AC1to3_GivenReadingRoute_WhenClientIdUsed_ThenReplaySafe()
    {
        var ctx = await fx.NewAssetAsync("r8-cid-meter");
        var meter = await R5Meters.CreateMeterAsync(ctx.Admin, ctx.Asset, R5Meters.Meter("Run hours", ctx.Hours));
        var at = DateTimeOffset.UtcNow;
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            return new { id, value = 100m + (id is null ? 0m : 5m), observedAt = at.AddMinutes(id is null ? -5 : 0), note = "Client id reading probe" };
        }

        await RouteContractAsync(ctx.Admin, $"/api/v1/meters/{meter}/readings", Body,
            () => new { id = sharedId, value = 999m, observedAt = at, note = "Client id reading probe" });
    }

    [Fact] // MR8-10 signature create
    public async Task MR810_AC1to3_GivenSignatureRoute_WhenClientIdUsed_ThenReplaySafe()
    {
        // Developer adjustment (R1a): a bare work order does not expect a signature (409 signature-not-expected);
        // the signable subjects are SIGNATURE STEPS from a checklist template (the Gate4ReviewFixTests fixture idiom).
        var x = await WoQa.SetupAsync(fx, "r8-cid-sign");
        var tec = await R3bQa.UserAsync(fx, x, "TEC", "cid", x.O.Org.SiteId);
        var (t, _) = await R4bQa.TemplateAsync(x, "R8 client id sign-off",
            [R4aQa.Step("signature", "Sign A", meaning: "Completed"), R4aQa.Step("signature", "Sign B", meaning: "Completed")]);
        var wo = await R4bQa.AssignedOrderAsync(fx, x, t, tec.Id);
        await WoQa.OkAsync(await R4bQa.StartAsync(x.Admin, wo), "start");
        var stepA = await R4aQa.StepIdAsync(x.Admin, wo, "Sign A");
        var stepB = await R4aQa.StepIdAsync(x.Admin, wo, "Sign B");
        var sharedId = default(Guid?);
        object Body(Guid? id)
        {
            sharedId ??= id; // Developer adjustment (R1a): the non-v7 AC3 probe must not overwrite the AC1 id
            return new { id, subjectType = "work_order_step", subjectId = id is null ? stepA : stepB, meaning = "Completed", credential = fx.Password };
        }

        await RouteContractAsync(tec.Client, "/api/v1/signatures", Body,
            () => new { id = sharedId, subjectType = "work_order_step", subjectId = stepB, meaning = "Verified", credential = fx.Password });
    }

    [Fact] // MR8-10 attachment multipart: clientFileId wired to uq_file_object_client_id (G10); replay answers the same attachment
    public async Task MR810_AC1to3_GivenAttachmentRoute_WhenClientFileIdUsed_ThenOneFileObject()
    {
        var (x, tec, wo) = await OrderAsync("r8-cid-file");
        var clientFileId = Guid.CreateVersion7();
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.4 client file id probe");

        async Task<(HttpStatusCode Status, string Body)> UploadAsync()
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", "probe.pdf");
            form.Add(new StringContent("none"), "label");
            form.Add(new StringContent(clientFileId.ToString()), "clientFileId");
            using (ApiClient.FlowScope(ApiClient.Op(Op(), "X-Client-Operation-Id"))) // different op each time, on purpose // FX13b-7: never the shared Headers
            {
                var res = await tec.Client.PostAsync($"/api/v1/work-orders/{wo}/attachments", form);
                return (res.StatusCode, await res.Content.ReadAsStringAsync());
            }
        }

        var first = await UploadAsync();
        Assert.True(first.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"first upload accepted ({(int)first.Status}: {first.Body})");
        var replay = await UploadAsync();
        Assert.True(replay.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"replayed upload accepted ({(int)replay.Status})");

        Assert.Equal(1L, await fx.AsAppAsync(x.O.Org.OrgId, c => Sql.ScalarAsync<long>(c,
            "SELECT count(*) FROM app.file_object WHERE client_file_id = @c", ("c", clientFileId))));
        Assert.Single(await R5aQa.AttachmentsAsync(tec.Client, wo), a => (string?)a["fileName"] == "probe.pdf");
    }

    [Fact] // MR8-09-AC3: after the idempotency key is purged, the client id alone still prevents a duplicate
    public async Task MR809_AC3_GivenPurgedKey_WhenReplayed_ThenClientIdPreventsDuplicate()
    {
        var (_, tec, wo) = await OrderAsync("r8-cid-purge");
        var id = Guid.CreateVersion7();
        var at = DateTimeOffset.UtcNow;
        var op = Op();
        var body = new { id, hours = 1.0m, occurredAt = at, note = "Purge replay probe" };
        var first = await PostAsync(tec.Client, $"/api/v1/work-orders/{wo}/time", body, op);
        Assert.True(first.Status is HttpStatusCode.Created or HttpStatusCode.OK, $"first create ({(int)first.Status}: {first.Body})");

        await fx.SuperExecAsync("DELETE FROM app.idempotency_key WHERE idempotency_key = @k" /* Developer adjustment (R1a): the column is idempotency_key */, ("k", op)); // the 720 h window has passed
        var replay = await PostAsync(tec.Client, $"/api/v1/work-orders/{wo}/time", body, op);
        Assert.True((int)replay.Status < 300, $"the replay after purge is recognised by the client id ({(int)replay.Status})");

        var time = await R5aQa.TimeAsync(tec.Client, wo);
        Assert.Single(R5aQa.Items(time["entries"] ?? time), e => (string?)e["note"] == "Purge replay probe");
    }
}
