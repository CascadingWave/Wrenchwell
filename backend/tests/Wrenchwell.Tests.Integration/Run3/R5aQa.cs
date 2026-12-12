using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R5a helpers (time entries and corrections, downtime through asset status events, parts placeholder and other costs,
/// order files and photos, per-asset outcomes, asset line add/remove, asset history: WOM-12, 17, 19, 21, 22, 23, MOB-09, WOM-16 AC4,
/// WOM-08 AC3). Contract: Runs/Run3/work/dev_scratch/briefs/R5a_contract.md (F68-F75, "API summary", events) and
/// FunctionalSpec_Wrenchwell_WorkOrders_v1 sections 4.2, 6.4, 7.5, 9.1, 11. Builds on WoQa, R3bQa, R4aQa, R4bQa.
/// Everything new is reached through HTTP or SQL text, so this project compiles before the round exists (red). Plain static methods.
///
/// Assumptions encoded (QA; the contract fixes routes, tables, codes and events but not every JSON name - the Developer rules at
/// Gate 3 if they differ; each assumption lives here once):
/// E1. Time start: POST /work-orders/{id}/time/start {} with X-Client-Operation-Id answers 201 (200 on a replay) with the entry view
///     {id, workOrderId, userId, userName, state running|stopped, startedAt, endedAt, occurredAt, recordedAt, hours, lateEntry,
///     lateReason, note, overLimit, corrections: [...]}. A second running timer of the same person (any order): 409 "timer_running".
///     An order that is not In progress: 409 (any code). The caller must be able to execute the order (TEC: assigned).
/// E2. Stop: POST /work-orders/{id}/time/{entryId}/stop {endedAt?, lateReason?} answers 200 with the entry view. endedAt earlier
///     than now beyond the late margin (rule workorders.late_margin_minutes) without a lateReason: 422 field "lateReason";
///     endedAt not after startedAt: 422 field "endedAt". The original start is kept.
/// E3. Manual: POST /work-orders/{id}/time {userId?, occurredAt, hours, note, lateReason} answers 201 with the entry view.
///     hours not &gt; 0: 422 field "hours"; occurredAt earlier than the margin without a lateReason: 422 field "lateReason";
///     another person's time without work_orders.edit: 403; a Closed order: 409 "use_addendum".
/// E4. Ask for a fix (TE4): POST /work-orders/{id}/time/{entryId}/ask-fix {reason} answers 200; only the owner (else 403); a blank
///     reason: 422 field "reason".
/// E5. Correction (TE5): POST /work-orders/{id}/time/{entryId}/correct {newValues: {hours?, occurredAt?, note?}, reason} answers 200
///     with the entry view whose "corrections" list carries {originalValues, newValues, reason, actorName, createdAt}; without
///     work_orders.correct 403; a blank reason 422 field "reason"; a Closed order 409 "use_addendum". The technician gets a
///     notification whose type code contains "correct" about the order or the entry.
/// E6. GET /work-orders/{id}/time answers {entries: [...], estimateHours, actualHours, varianceHours} (the three numbers may sit in a
///     nested "totals" object). Rate and cost fields are omitted for callers without work_orders.view_costs (spec 8).
/// E7. Timer limit (F68): rule key ending "timer_max_hours" (platform default 12). Opening the time view of an order with a timer
///     running past it flags the entry (overLimit true) and notifies the owner once (a notification type code containing "timer").
/// E8. Downtime: POST /work-orders/{id}/downtime {assetId, down, occurredAt, reasonId, lateReason} with X-Client-Operation-Id
///     answers 201 (or 200); down true needs a reasonId from the "Out-of-service reason" list (422 field "reasonId"); an asset not
///     on the order (or outside the caller's scope) 404; the caller needs work_orders.execute or work_orders.edit on the order.
///     GET /work-orders/{id}/downtime answers {assets: [{assetId, lineId, intervals: [{startedAt, endedAt (null = open), sources:
///     [manual|work_order|out_of_service|import]}]}]} (or {items} or a bare array of the same).
/// E9. Part lines: POST /work-orders/{id}/part-lines {workOrderAssetId?, itemRef?, description, quantity, unit, unitCostUsd?,
///     nonCatalogue} with X-Client-Operation-Id answers 201 {id, description, quantity, unit, unitCostUsd, nonCatalogue, reviewFlag,
///     state planned|used, warning?, rowVersion}; GET answers {items, notice} (or a bare array); PUT .../part-lines/{lineId}
///     {state, quantity, rowVersion} 200; GET .../part-lines/suggest?q= answers string[] or [{description}] (or {items}).
///     work_orders.execute or work_orders.edit may add (TEC can: spec 9.1 execute screen); AUD 403. Description over the cap: 422
///     field "description". A one-off line on a safety-flagged order carries a warning "Unreviewed part on a safety-flagged asset".
/// E10. Other costs: POST /work-orders/{id}/other-costs {description, categoryId (list "Other cost category"), amountUsd, occurredAt}
///     201; GET answers an array or {items}.
/// E11. Files: POST /work-orders/{id}/attachments (multipart "file" + form field "label" before|after|none) with
///     X-Client-Operation-Id (the client file id; a replay answers the same attachment) answers 201 {id, fileId, fileName, label};
///     HEIC/WebP 415 or 422 with the D6 message; content not matching the name 415 or 422; Closed 409 "use_addendum".
///     GET .../attachments answers an array or {items}; GET .../attachments/{attId}/content answers the bytes with
///     Content-Disposition attachment and X-Content-Type-Options nosniff; each download is audited (an action containing
///     "download" on the attachment, its file or the order).
/// E12. Outcome: PUT /work-orders/{id}/assets/{lineId}/outcome {outcome, failureOccurredAt, failureTimeUnknown, notes, rowVersion}
///     where rowVersion is the LINE's (read from the view's assets[].rowVersion, else the row). Failed with neither a time nor
///     unknown: 422 field "failureOccurredAt". The view's assets[] gain outcome, failureOccurredAt, failureTimeUnknown, rowVersion.
/// E13. Lines: POST /work-orders/{id}/assets {assetId} answers 201 or 200; POST /work-orders/{id}/assets/{lineId}/remove {reason}
///     answers 200; no DELETE route; a blank reason 422 field "reason"; a line with steps, time or downtime 409
///     "asset_line_has_work"; both need work_orders.edit; a removed line leaves the view's assets[] (or carries removed true);
///     the row keeps removed_at, removed_by, removal_reason.
/// E14. History: GET /work-orders/{id}/asset-history?assetId=&amp;limit=5&amp;before= answers {items: [{workOrderId or id, number, title,
///     outcome, ...}], nextCursor (null on the last page)}; "before" takes the cursor.
/// E15. Tables: app.time_entry (work_order_id, user_id, role_id, started_at, ended_at, occurred_at, recorded_at, late_entry,
///     late_reason, rate_snapshot_usd, state, note), app.time_entry_correction (time_entry_id, reason), app.work_order_part_line
///     (work_order_id, description, unit_cost_usd, non_catalogue, review_flag, state), app.work_order_other_cost (work_order_id),
///     app.asset_status_event.source / work_order_id, app.work_order_asset.removed_at / removed_by / removal_reason.
/// Audit events (contract): workorders.timeentry.{started,stopped,added,correction_requested,corrected}, workorders.downtime.recorded,
/// workorders.partline.{added,updated}, workorders.othercost.added, workorders.attachment.added,
/// workorders.workorderasset.{outcome_recorded,added,removed}, workorders.workorder.safety_unflagged; counted on the record's own id
/// OR the order id.
/// </summary>
public static class R5aQa
{
    public const string Base = WoQa.Base;
    public const string OpHeader = R4aQa.OpHeader;
    public const string UseAddendum = "use_addendum";
    public const string TimerRunning = "timer_running";
    public const string LineHasWork = "asset_line_has_work";
    public const string StockNotice = "Parts are listed here for the record. Stock is not tracked yet.";
    public const string NotTracked = "Not tracked";
    public const string SafetyPartWarning = "Unreviewed part on a safety-flagged asset";
    public const string OosReasons = "Out-of-service reason";
    public const string OtherCostCategory = "Other cost category";

    public const string TimeStarted = "workorders.timeentry.started";
    public const string TimeStopped = "workorders.timeentry.stopped";
    public const string TimeAdded = "workorders.timeentry.added";
    public const string TimeFixAsked = "workorders.timeentry.correction_requested";
    public const string TimeCorrected = "workorders.timeentry.corrected";
    public const string DowntimeRecorded = "workorders.downtime.recorded";
    public const string PartAdded = "workorders.partline.added";
    public const string PartUpdated = "workorders.partline.updated";
    public const string OtherCostAdded = "workorders.othercost.added";
    public const string AttachmentAdded = "workorders.attachment.added";
    public const string OutcomeRecorded = "workorders.workorderasset.outcome_recorded";
    public const string LineAdded = "workorders.workorderasset.added";
    public const string LineRemoved = "workorders.workorderasset.removed";
    public const string SafetyUnflagged = "workorders.workorder.safety_unflagged";

    // ------------------------------------------------------------------------------------------- orders

    /// <summary>An order on <paramref name="assets"/> (default the plain asset) assigned to <paramref name="tec"/> and started by them (In progress).</summary>
    public static async Task<Guid> InProgressAsync(TestDatabase fx, WoQa.Ctx x, R3bQa.U tec, Guid[]? assets = null, decimal? estimatedHours = null, string title = "Replace seal on transfer pump 2",
        Guid? location = null)
    {
        var (wo, _) = await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: title, type: x.TypeCorrective, assets: assets ?? [x.PlainAsset], estimatedHours: estimatedHours,
            location: location, description: "Seal leaking at drive end"));
        await R3bQa.AssignOkAsync(x.Admin, wo, [tec.Id], ack: true, reason: "QA set-up");
        await WoQa.OkAsync(await R4bQa.StartAsync(tec.Client, wo), "start as the technician");
        return wo;
    }

    /// <summary>Moves an order to Closed in SQL (the close transition and closeout are R6), as FailedStepFollowUpTests does.</summary>
    public static Task CloseInDbAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w", ("w", wo)), commit: true);

    public static string Op() => Guid.CreateVersion7().ToString();

    private static Task<HttpResponseMessage> WithOp(ApiClient c, string? op, Func<Task<HttpResponseMessage>> call) => R4aQa.WithOpAsync(c, op ?? Op(), call);

    public static async Task<JsonObject> CreatedOrOkAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{what}: expected 201/200, got {(int)res.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? [] : (JsonNode.Parse(text) as JsonObject)!;
    }

    /// <summary>A list answer: a bare array, or the array under "items", "entries" or "assets".</summary>
    public static JsonObject[] Items(JsonNode? node)
    {
        var arr = node switch
        {
            JsonArray a => a,
            JsonObject o => (o["items"] ?? o["entries"] ?? o["assets"]) as JsonArray,
            _ => null,
        };
        return arr is null ? [] : [.. arr.Where(n => n is JsonObject).Select(n => n!.AsObject())];
    }

    public static async Task<JsonNode?> OkNodeAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{what}: expected 200, got {(int)res.StatusCode}: {text}");
        return JsonNode.Parse(text);
    }

    // ------------------------------------------------------------------------------------------- time (E1-E7)

    public static Task<HttpResponseMessage> StartTimerAsync(ApiClient c, Guid wo, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/time/start", new { }));

    public static async Task<Guid> StartTimerOkAsync(ApiClient c, Guid wo) => WoQa.Id(await CreatedOrOkAsync(await StartTimerAsync(c, wo), "start timer"));

    public static Task<HttpResponseMessage> StopTimerAsync(ApiClient c, Guid wo, Guid entry, DateTimeOffset? endedAt = null, string? lateReason = null, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/time/{entry}/stop", new { endedAt, lateReason }));

    public static object ManualBody(decimal? hours, DateTimeOffset? occurredAt = null, Guid? userId = null, string? note = "Replaced the seal", string? lateReason = null) =>
        new { userId, occurredAt = occurredAt ?? DateTimeOffset.UtcNow, hours, note, lateReason };

    public static Task<HttpResponseMessage> AddTimeAsync(ApiClient c, Guid wo, object body, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/time", body));

    public static async Task<Guid> AddTimeOkAsync(ApiClient c, Guid wo, decimal hours, DateTimeOffset? occurredAt = null, Guid? userId = null, string? lateReason = null) =>
        WoQa.Id(await CreatedOrOkAsync(await AddTimeAsync(c, wo, ManualBody(hours, occurredAt, userId, lateReason: lateReason)), "add time"));

    public static Task<HttpResponseMessage> AskFixAsync(ApiClient c, Guid wo, Guid entry, string? reason) =>
        c.PostAsync($"{Base}/{wo}/time/{entry}/ask-fix", new { reason });

    public static Task<HttpResponseMessage> CorrectAsync(ApiClient c, Guid wo, Guid entry, decimal? hours, string? reason, string? note = null) =>
        c.PostAsync($"{Base}/{wo}/time/{entry}/correct", new { newValues = new { hours, occurredAt = (DateTimeOffset?)null, note }, reason });

    public static Task<HttpResponseMessage> TimeViewAsync(ApiClient c, Guid wo) => c.GetAsync($"{Base}/{wo}/time");

    public static async Task<JsonObject> TimeAsync(ApiClient c, Guid wo) => await WoQa.OkAsync(await TimeViewAsync(c, wo), "GET time");

    public static JsonObject Entry(JsonObject time, Guid entry) => Items(time).Single(e => WoQa.Id(e) == entry);

    /// <summary>A number of the time view (estimateHours, actualHours, varianceHours) at the top or under "totals".</summary>
    public static decimal? Total(JsonObject time, string name)
    {
        var n = time[name] ?? time["totals"]?[name];
        return n is null ? null : (decimal)n;
    }

    // ------------------------------------------------------------------------------------------- downtime (E8)

    public static Task<HttpResponseMessage> DowntimeAsync(ApiClient c, Guid wo, Guid asset, bool down, DateTimeOffset? occurredAt = null, Guid? reasonId = null, string? lateReason = null,
        string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/downtime", new { assetId = asset, down, occurredAt, reasonId, lateReason }));

    public static async Task DowntimeOkAsync(ApiClient c, Guid wo, Guid asset, bool down, DateTimeOffset? occurredAt = null, Guid? reasonId = null, string? lateReason = null) =>
        await CreatedOrOkAsync(await DowntimeAsync(c, wo, asset, down, occurredAt, reasonId, lateReason), down ? "asset down" : "asset up");

    public sealed record Interval(DateTimeOffset Start, DateTimeOffset? End, string[] Sources);

    /// <summary>The merged intervals of one asset in GET /work-orders/{id}/downtime.</summary>
    public static async Task<Interval[]> IntervalsAsync(ApiClient c, Guid wo, Guid asset)
    {
        var node = await OkNodeAsync(await c.GetAsync($"{Base}/{wo}/downtime"), "GET downtime");
        var row = Items(node).FirstOrDefault(a => (string?)a["assetId"] == asset.ToString());
        if (row is null) return [];
        return [.. Items(new JsonObject { ["items"] = row["intervals"]?.DeepClone() }).Select(i => new Interval(
            (DateTimeOffset)(i["startedAt"] ?? i["start"])!,
            (i["endedAt"] ?? i["end"]) is { } e ? (DateTimeOffset)e : null,
            i["sources"] is JsonArray s ? [.. s.Select(v => (string)v!)] : []))];
    }

    public static Task<long> WoStatusEventsAsync(TestDatabase fx, Guid org, Guid wo, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a AND work_order_id = @w AND source = 'work_order'", ("a", asset), ("w", wo));

    public static Task<long> AssetEventsAsync(TestDatabase fx, Guid org, Guid asset) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.asset_status_event WHERE asset_id = @a", ("a", asset));

    public static Task<Guid> ReasonAsync(TestDatabase fx, Guid org, string code = "breakdown") => R4Assets.ListValueAsync(fx, org, OosReasons, code);

    // ------------------------------------------------------------------------------------------- parts and other costs (E9, E10)

    public static object PartBody(string? description, decimal? quantity = 2m, string? unit = "each", bool nonCatalogue = false, decimal? unitCostUsd = null, Guid? line = null,
        string? itemRef = null) =>
        new { workOrderAssetId = line, itemRef, description, quantity, unit, unitCostUsd, nonCatalogue };

    public static Task<HttpResponseMessage> AddPartAsync(ApiClient c, Guid wo, object body, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/part-lines", body));

    public static Task<HttpResponseMessage> PartsAsync(ApiClient c, Guid wo) => c.GetAsync($"{Base}/{wo}/part-lines");

    public static Task<HttpResponseMessage> PutPartAsync(ApiClient c, Guid wo, Guid line, string state, decimal quantity, int rowVersion) =>
        c.PutAsync($"{Base}/{wo}/part-lines/{line}", new { state, quantity, rowVersion });

    /// <summary>The suggestions as plain descriptions (string[] or [{description}], bare or under items).</summary>
    public static async Task<string[]> SuggestAsync(ApiClient c, Guid wo, string q)
    {
        var node = await OkNodeAsync(await c.GetAsync($"{Base}/{wo}/part-lines/suggest?q={Uri.EscapeDataString(q)}"), "suggest");
        var arr = node as JsonArray ?? node?["items"] as JsonArray ?? [];
        return [.. arr.Select(n => n is JsonObject o ? (string?)o["description"] ?? string.Empty : (string?)n ?? string.Empty)];
    }

    public static Task<HttpResponseMessage> AddOtherCostAsync(ApiClient c, Guid wo, string? description, Guid? categoryId, decimal? amountUsd) =>
        c.PostAsync($"{Base}/{wo}/other-costs", new { description, categoryId, amountUsd, occurredAt = DateTimeOffset.UtcNow });

    // ------------------------------------------------------------------------------------------- files (E11)

    public static Task<HttpResponseMessage> AttachAsync(ApiClient c, Guid wo, byte[] bytes, string fileName, string contentType, string label = "none", string? op = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        form.Add(new StringContent(label), "label");
        return WithOp(c, op, () => c.SendAsync(HttpMethod.Post, $"{Base}/{wo}/attachments", form));
    }

    public static async Task<JsonObject[]> AttachmentsAsync(ApiClient c, Guid wo) => Items(await OkNodeAsync(await c.GetAsync($"{Base}/{wo}/attachments"), "GET attachments"));

    public static Task<HttpResponseMessage> ContentAsync(ApiClient c, Guid wo, Guid att) => c.GetAsync($"{Base}/{wo}/attachments/{att}/content");

    // ------------------------------------------------------------------------------------------- lines and outcomes (E12, E13)

    public static JsonObject[] Lines(JsonObject view) =>
        [.. view["assets"]!.AsArray().Select(a => a!.AsObject()).Where(a => !((bool?)a["removed"] ?? false))];

    public static Guid LineOf(JsonObject view, Guid asset) => Guid.Parse((string)Lines(view).Single(l => (string?)l["assetId"] == asset.ToString())["lineId"]!);

    public static async Task<int> LineRvAsync(TestDatabase fx, ApiClient c, Guid org, Guid wo, Guid line)
    {
        var res = await WoQa.GetAsync(c, wo);
        if (res.StatusCode == HttpStatusCode.OK)
        {
            var hit = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)!["assets"]!.AsArray()
                .FirstOrDefault(a => (string?)a!["lineId"] == line.ToString())?["rowVersion"];
            if (hit is not null) return (int)hit;
        }

        return await fx.AsAppAsync(org, conn => Sql.ScalarAsync<int>(conn, "SELECT row_version FROM app.work_order_asset WHERE id = @l", ("l", line)));
    }

    public static async Task<HttpResponseMessage> OutcomeAsync(TestDatabase fx, ApiClient c, Guid org, Guid wo, Guid line, string outcome, DateTimeOffset? failureOccurredAt = null,
        bool failureTimeUnknown = false, string? notes = null, int? rowVersion = null) =>
        await c.PutAsync($"{Base}/{wo}/assets/{line}/outcome", new
        {
            outcome, failureOccurredAt, failureTimeUnknown, notes, rowVersion = rowVersion ?? await LineRvAsync(fx, c, org, wo, line),
        });

    public static Task<HttpResponseMessage> AddLineAsync(ApiClient c, Guid wo, Guid asset) => c.PostAsync($"{Base}/{wo}/assets", new { assetId = asset });

    public static Task<HttpResponseMessage> RemoveLineAsync(ApiClient c, Guid wo, Guid line, string? reason = "Added by mistake") =>
        c.PostAsync($"{Base}/{wo}/assets/{line}/remove", new { reason });

    /// <summary>"outcome|failure_occurred_at set|failure_time_unknown|notes" of a line row.</summary>
    public static Task<string> LineRowAsync(TestDatabase fx, Guid org, Guid line) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(outcome, '') || '|' || (failure_occurred_at IS NOT NULL)::text || '|' || failure_time_unknown::text || '|' || coalesce(notes, '')
            FROM app.work_order_asset WHERE id = @l
            """, ("l", line)));

    // ------------------------------------------------------------------------------------------- history (E14)

    public static Task<HttpResponseMessage> HistoryAsync(ApiClient c, Guid wo, Guid asset, int limit = 5, string? before = null) =>
        c.GetAsync($"{Base}/{wo}/asset-history?assetId={asset}&limit={limit}" + (before is null ? string.Empty : $"&before={Uri.EscapeDataString(before)}"));

    public static Guid HistoryId(JsonObject o) => Guid.Parse((string?)o["workOrderId"] ?? (string)o["id"]!);

    // ------------------------------------------------------------------------------------------- audit, notices, rows

    /// <summary>Audit events of an action on the order or on any R5a child row of it (time, corrections, parts, costs, attachments, lines).</summary>
    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnOrder})", ("a", action), ("w", wo));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND ({OnOrder})
            """, ("a", action), ("w", wo)));

    private const string OnOrder = """
        entity_id = @w
        OR entity_id IN (SELECT id FROM app.work_order_asset WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_attachment WHERE work_order_id = @w)
        OR entity_id IN (SELECT file_id FROM app.work_order_attachment WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.time_entry WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_part_line WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_other_cost WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.asset_status_event WHERE work_order_id = @w)
        """;

    /// <summary>Notifications to a user whose type code contains <paramref name="codePart"/>, about the order or any of its time entries.</summary>
    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, Guid user, string codePart, Guid wo) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code LIKE '%' || @p || '%' AND n.recipient_user_id = @u
            AND (n.subject_record_id = @w OR n.subject_record_id IN (SELECT id FROM app.time_entry WHERE work_order_id = @w))
            """, ("p", codePart), ("u", user), ("w", wo));

    public static Task<long> TimeRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.time_entry WHERE work_order_id = @w", ("w", wo));

    /// <summary>The entry row as JSON without its state and bookkeeping columns (what must never change after stop).</summary>
    public static Task<string> EntryValuesAsync(TestDatabase fx, Guid org, Guid entry) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT (to_jsonb(t) - 'state' - 'updated_at' - 'updated_by' - 'row_version')::text FROM app.time_entry t WHERE id = @e", ("e", entry)));

    public static Task<long> CorrectionRowsAsync(TestDatabase fx, Guid org, Guid entry) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.time_entry_correction WHERE time_entry_id = @e", ("e", entry));

    public static Task<long> PartRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_part_line WHERE work_order_id = @w", ("w", wo));

    public static Task<long> AttachmentRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_attachment WHERE work_order_id = @w", ("w", wo));

    /// <summary>Moves a running entry's start back by <paramref name="hours"/> (the "came back an hour later" / forgotten timer simulation).</summary>
    public static Task BackdateStartAsync(TestDatabase fx, Guid org, Guid entry, double hours) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c,
            "UPDATE app.time_entry SET started_at = started_at - make_interval(secs => @s), occurred_at = occurred_at - make_interval(secs => @s), row_version = row_version + 1 WHERE id = @e",
            ("s", hours * 3600d), ("e", entry)), commit: true);

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
