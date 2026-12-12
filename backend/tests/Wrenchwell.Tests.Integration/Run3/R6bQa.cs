using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R6b helpers (after the seal: addenda and correction requests WOM-30, reopen WOM-31, follow-up WOM-32, retention banner and
/// no delete WOM-49, PEN-13 AC2, WOM-23 AC3, WOM-64 AC4, labour rate admin WOM-18 AC2). Contract: Runs/Run3/work/dev_scratch/briefs/
/// R6b_contract.md (F105-F112, "Tests") and FunctionalSpec_Wrenchwell_Closeout_v1 sections 4, 6.1 V6, 6.3, 9.1, 9.2, 10.2, 13. Builds on
/// WoQa, R3bQa, R4bQa, R5aQa, R5bQa and R6aQa (a Closed order is reached through the R6a closeout, verify and close routes). Everything new
/// is reached through HTTP or SQL text, so this project compiles before the round exists (red). Plain static methods.
///
/// Assumptions encoded (QA; the contract fixes routes, codes, events and tables but not every JSON name - the Developer rules at Gate 3
/// if they differ; each assumption lives here once):
/// H1. Addendum (SL2, F105): POST /work-orders/{id}/addenda {reason, targetKind field|time_entry|step|attachment|cost|other, targetId,
///     fieldName, newValue, body, costImpactNote, correctionRequestId, signature} with X-Client-Operation-Id answers 201 (200 on a replay
///     of the same operation id, which writes nothing twice) with the addendum view {id, seq, reason, targetKind, targetId, fieldName,
///     oldValue, newValue, body, costImpactNote, correctionRequestId, createdBy, createdByName, occurredAt, recordedAt, signatureId,
///     attachments}. oldValue is READ FROM THE RECORD by the server; an "oldValue" sent by the client is ignored. Needs
///     work_orders.correct (else 403; F105 overrules the entry's "edit"); another organization 404; an order that is not Closed 409
///     (any code); a blank reason 422 field "reason"; a targetKind outside the list 422 field "targetKind"; targetKind field without
///     fieldName 422 field "fieldName". GET /work-orders/{id}/addenda answers the list (array or {items}) in seq order.
/// H2. Field names for targetKind field are the order view's JSON names (title, description, ...); for time_entry the field is "hours"
///     and oldValue is the entry's hours as text (invariant, "2" or "2.00").
/// H3. Addendum attachment (WOM-23 AC3, F106): POST /work-orders/{id}/addenda/{addendumId}/attachments (multipart "file" + form field
///     "label", as R5a E11) with X-Client-Operation-Id answers 201 {id, fileId, addendumId, ...}; it is stored as a work_order_attachment
///     row with addendum_id set. The R5a route POST /work-orders/{id}/attachments on a Closed order still answers 409 use_addendum.
/// H4. Sealed edits (F105): PATCH of a Closed order answers 409 wo_sealed whose body carries "offer": "addendum".
/// H5. Correction requests (SL3/SL4, F107): POST /work-orders/{id}/correction-requests {targetKind, targetId, reason, requestedValue}
///     with X-Client-Operation-Id answers 201 (200 on a replay) {id, status requested, targetKind, targetId, reason, requestedValue,
///     originalValue (read from the record), requestedBy}; any assignee or a work_orders.execute holder at the site (else 403); a blank
///     reason 422 field "reason"; only on a Closed order (409 otherwise). GET /work-orders/{id}/correction-requests lists them.
///     Decide: POST .../correction-requests/{crId}/file {addendum fields of H1 without correctionRequestId} answers 200 or 201 with
///     {status filed, addendumId} (or the addendum view whose correctionRequestId is the request); POST .../{crId}/decline {reason}
///     answers 200 {status declined}; both need work_orders.correct (else 403); a decided request answers 409 when decided again.
///     work_orders.correct holders get notification type work_order_correction_requested.
/// H6. Ask for a fix routed by status (F107): POST /work-orders/{id}/time/{entryId}/ask-fix {reason, requestedValue?} on a Closed order
///     answers 200 or 201 and creates one app.work_order_correction_request (target_kind time_entry, target_id the entry); no
///     app.time_entry_correction row. On an open order it stays the R5a time_entry_correction (R5a E4).
/// H7. Reopen (WO15, SL5, F108): POST /work-orders/{id}/reopen {reason, rowVersion} answers 200 with the order view (status
///     in_progress). Refusals: sealed regulated 409 wo_sealed_regulated with "Regulated records take addenda only"; outside the window
///     409 wo_reopen_window whose body names the last allowed date (yyyy-MM-dd, any key); no work_orders.reopen 403; another
///     organization 404; a blank reason 422 field "reason". The window is closeout.reopen_window_days counted from last_closed_at
///     (inclusive: closed exactly N days ago is still inside).
/// H8. Follow-up (WOM-32, 10.2, F109): POST /work-orders/{id}/follow-ups {clientId, title, description, priorityId} with
///     X-Client-Operation-Id = clientId answers 201 (200 on a replay; the same id) with the child order view; parent Completed or Closed
///     only (409 otherwise); work_orders.create (else 403); another organization 404. GET /work-orders/{id}/follow-ups answers the
///     children (array or {items}); the child's view carries parentWorkOrderId.
/// H9. Retention banner (WOM-49, F110): GET /work-orders/{id}/retention answers {recordType, retentionPeriod (text or null), status
///     "held"|"kept", legalHold (bool), label "Retention: held"|"Retention: kept"} for records.view holders (else 403); another
///     organization 404. Holds are placed through the existing /api/v1/records/holds route.
/// H10. Labour rates (WOM-18 AC2, F111): GET /api/v1/admin/labor-rates answers the versions (array or {items}) of {id, roleId, roleName,
///     ratePerHourUsd, effectiveFrom} for work_orders.view_costs holders (else 403); POST {roleId, ratePerHourUsd, effectiveFrom} answers
///     201 for work_orders.administer (else 403) and always INSERTS a new version (no PUT/PATCH/DELETE route); rate not &gt; 0 is a 422
///     field "ratePerHourUsd". Audited workorders.laborrate.changed.
/// H11. Tables (contract, spec 4): app.work_order_addendum (org_id, id, work_order_id, seq, reason, target_kind, target_id, field_name,
///     old_value, new_value, body, cost_impact_note, correction_request_id, created_by, updated_by, occurred_at, recorded_at,
///     signature_id); app.work_order_correction_request (org_id, id, work_order_id, target_kind, target_id, requested_by, reason, status,
///     addendum_id, decided_by, decided_at, decline_reason, created_by, updated_by). The columns not named in the SQL of the tests are
///     nullable or defaulted. A signature on an addendum has subject_type 'work_order_addendum' (M042 widens the CHECK); its signer_role
///     is 'author' when M042 adds it, else 'acknowledger' (the test reads the CHECK).
/// H12. Audit events are counted on the order id OR any closeout round, signature, addendum, correction request, attachment or time
///     entry of it (the builder chooses the entity).
/// H13. Notifications: the previous verifier of a safety-flagged order gets work_order_reopened at a reopen.
/// </summary>
public static class R6bQa
{
    public const string Base = WoQa.Base;
    public const string LaborRates = "/api/v1/admin/labor-rates";

    public const string SealedCode = "wo_sealed";
    public const string SealedRegulatedCode = "wo_sealed_regulated";
    public const string ReopenWindowCode = "wo_reopen_window";
    public const string UseAddendumCode = "use_addendum";
    public const string RegulatedText = "Regulated records take addenda only";

    public const string AddendumAdded = "workorders.addendum.added";
    public const string CorrectionRequested = "workorders.correction.requested";
    public const string CorrectionFiled = "workorders.correction.filed";
    public const string CorrectionDeclined = "workorders.correction.declined";
    public const string WoReopened = "workorders.workorder.reopened";
    public const string CloseoutSuperseded = "workorders.closeout.superseded";
    public const string SignatureSuperseded = "workorders.signature.superseded";
    public const string FollowUpCreated = "workorders.workorder.follow_up_created";
    public const string LaborRateChanged = "workorders.laborrate.changed";
    public const string NoticeCorrectionRequested = "work_order_correction_requested";
    public const string NoticeReopened = "work_order_reopened";

    public const string AddendumLabel = "Addendum";
    public const string CommentLabel = "Comment (not an addendum)";
    public const string CommentsAfterClosing = "Comments after closing - not a correction";

    public static string Op() => Guid.CreateVersion7().ToString();

    private static Task<HttpResponseMessage> WithOp(ApiClient c, string? op, Func<Task<HttpResponseMessage>> call) => R4aQa.WithOpAsync(c, op ?? Op(), call);

    // ------------------------------------------------------------------------------------------- closed orders (R6a routes)

    public sealed record Closed(WoQa.Ctx X, R3bQa.U Tec, Guid Wo, Guid Asset);

    /// <summary>
    /// A routine-level order on a low-risk asset, worked by a technician (optionally with time), completed (nothing found, no verification
    /// needed) and closed by the administrator (V5): Closed and sealed, not regulated unless the type is.
    /// </summary>
    public static async Task<Closed> ClosedAsync(TestDatabase fx, string key, Guid? type = null, decimal hours = 0m, decimal? tecRate = null)
    {
        var x = await WoQa.SetupAsync(fx, key);
        if (tecRate is { } rate) await R6aQa.LaborRateAsync(fx, x, WoQa.Roles("TEC"), rate);
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "r6b", x.O.Org.SiteId);
        var asset = await R6aQa.LowRiskAssetAsync(fx, x);
        var wo = await R6aQa.InProgressAsync(fx, x, tec, type ?? x.TypeRoutinePm, [asset]);
        if (hours > 0) await R5aQa.AddTimeOkAsync(tec.Client, wo, hours);
        await R6aQa.CompleteOkAsync(tec.Client, wo, await R6aQa.CloseoutBodyForAsync(tec.Client, wo));
        if (await fx.DbStatusAsync(x.Org, wo) != "closed") await WoQa.OkAsync(await R6aQa.CloseAsync(x.Admin, wo), "close (V5)");
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
        return new Closed(x, tec, wo, asset);
    }

    public sealed record Verified(WoQa.Ctx X, R3bQa.U Tec, R3bQa.U Sup, Guid Wo);

    /// <summary>The safety-flagged order completed by a technician (completer signature) and verified by an independent supervisor (verifier signature): Closed.</summary>
    public static async Task<Verified> VerifiedAsync(TestDatabase fx, string key)
    {
        var x = await WoQa.SetupAsync(fx, key);
        var tec = await R6aQa.SignerAsync(fx, x, "TEC", "r6bc", x.O.Org.SiteId);
        var sup = await R6aQa.SignerAsync(fx, x, "SUP", "r6bv");
        var wo = await R6aQa.SafetyCompletedAsync(fx, x, tec);
        await R6aQa.VerifyOkAsync(sup.Client, wo);
        Assert.Equal("closed", await fx.DbStatusAsync(x.Org, wo));
        return new Verified(x, tec, sup, wo);
    }

    /// <summary>Sets the type setting's regulated flag (PUT /work-orders/settings/types/{id}; the rest copied from GET).</summary>
    public static async Task SetRegulatedAsync(WoQa.Ctx x, Guid type, bool regulated)
    {
        var t = (await WoQa.TypesAsync(x.Admin)).Single(v => Guid.Parse((string)v["valueId"]!) == type);
        var body = new
        {
            label = (string?)t["label"],
            closeoutLevel = (string?)t["closeoutLevel"],
            verificationRequired = (bool)t["verificationRequired"]!,
            approvalRequired = (bool)t["approvalRequired"]!,
            plannedDefault = (bool)t["plannedDefault"]!,
            regulated,
            active = (bool)t["active"]!,
            rowVersion = (int)t["rowVersion"]!,
        };
        await WoQa.OkAsync(await x.Admin.PutAsync($"{WoQa.Base}/settings/types/{type}", body), "PUT type regulated");
    }

    /// <summary>
    /// Moves a Closed order's close times back by <paramref name="days"/> (test set-up only: the seal triggers are switched off for this
    /// one statement on a superuser session, the BrowserAndTimelineTests pattern; first and last closed move together).
    /// </summary>
    public static async Task BackdateCloseAsync(TestDatabase fx, Guid wo, double days)
    {
        await using var c = await fx.OpenAsync(DbRole.Super);
        await Sql.ExecAsync(c, "SET session_replication_role = replica");
        try
        {
            await Sql.ExecAsync(c, """
                UPDATE app.work_order SET last_closed_at = last_closed_at - make_interval(secs => @s),
                  first_closed_at = first_closed_at - make_interval(secs => @s) WHERE id = @w
                """, ("s", days * 86400d), ("w", wo));
        }
        finally
        {
            await Sql.ExecAsync(c, "SET session_replication_role = origin");
        }
    }

    // ------------------------------------------------------------------------------------------- addenda (H1-H4)

    public static Dictionary<string, object?> Addendum(string? reason = "Wrong part number recorded at closeout", string? targetKind = "other", Guid? targetId = null,
        string? fieldName = null, string? newValue = null, string? body = "Correct belt is B-88", string? costImpactNote = null, Guid? correctionRequestId = null,
        string? oldValue = null) => new()
    {
        ["reason"] = reason,
        ["targetKind"] = targetKind,
        ["targetId"] = targetId,
        ["fieldName"] = fieldName,
        ["newValue"] = newValue,
        ["body"] = body,
        ["costImpactNote"] = costImpactNote,
        ["correctionRequestId"] = correctionRequestId,
        ["oldValue"] = oldValue, // ignored by the server (H1); sent by some tests to prove it
        ["signature"] = null,
    };

    public static Task<HttpResponseMessage> AddAddendumAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/addenda", body));

    public static async Task<JsonObject> AddAddendumOkAsync(ApiClient c, Guid wo, Dictionary<string, object?> body, string? op = null) =>
        await R5bQa.CreatedAsync(await AddAddendumAsync(c, wo, body, op), "add addendum");

    public static async Task<JsonObject[]> AddendaAsync(ApiClient c, Guid wo) => R5aQa.Items(await R5aQa.OkNodeAsync(await c.GetAsync($"{Base}/{wo}/addenda"), "GET addenda"));

    public static Task<HttpResponseMessage> AttachToAddendumAsync(ApiClient c, Guid wo, Guid addendum, byte[] bytes, string fileName, string contentType, string label = "after",
        string? op = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        form.Add(new StringContent(label), "label");
        return WithOp(c, op, () => c.SendAsync(HttpMethod.Post, $"{Base}/{wo}/addenda/{addendum}/attachments", form));
    }

    public static Task<long> AddendumRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_addendum WHERE work_order_id = @w", ("w", wo));

    public static Task<JsonObject> AddendumRowAsync(TestDatabase fx, Guid org, Guid addendum) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(a)::text FROM app.work_order_addendum a WHERE id = @id", addendum);

    // ------------------------------------------------------------------------------------------- correction requests (H5, H6)

    public static Task<HttpResponseMessage> RequestCorrectionAsync(ApiClient c, Guid wo, string targetKind, Guid? targetId, string? reason, string? requestedValue = null,
        string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/correction-requests", new { targetKind, targetId, reason, requestedValue }));

    public static async Task<JsonObject[]> CorrectionRequestsAsync(ApiClient c, Guid wo) =>
        R5aQa.Items(await R5aQa.OkNodeAsync(await c.GetAsync($"{Base}/{wo}/correction-requests"), "GET correction requests"));

    public static Task<HttpResponseMessage> FileRequestAsync(ApiClient c, Guid wo, Guid request, Dictionary<string, object?> addendum) =>
        c.PostAsync($"{Base}/{wo}/correction-requests/{request}/file", addendum);

    public static Task<HttpResponseMessage> DeclineRequestAsync(ApiClient c, Guid wo, Guid request, string? reason) =>
        c.PostAsync($"{Base}/{wo}/correction-requests/{request}/decline", new { reason });

    public static Task<HttpResponseMessage> AskFixAsync(ApiClient c, Guid wo, Guid entry, string? reason, string? requestedValue = null, string? op = null) =>
        WithOp(c, op, () => c.PostAsync($"{Base}/{wo}/time/{entry}/ask-fix", new { reason, requestedValue }));

    public static Task<long> CorrectionRequestRowsAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order_correction_request WHERE work_order_id = @w", ("w", wo));

    public static Task<JsonObject> CorrectionRequestRowAsync(TestDatabase fx, Guid org, Guid request) =>
        R6aQa.RowAsync(fx, org, "SELECT to_jsonb(r)::text FROM app.work_order_correction_request r WHERE id = @id", request);

    // ------------------------------------------------------------------------------------------- reopen (H7)

    public static async Task<HttpResponseMessage> ReopenAsync(ApiClient c, Guid wo, string? reason = "Leak returned after restart", ApiClient? rvFrom = null) =>
        await c.PostAsync($"{Base}/{wo}/reopen", new { reason, rowVersion = await R3bQa.RvAsync(rvFrom ?? c, wo) });

    public static async Task<JsonObject> ReopenOkAsync(ApiClient c, Guid wo, string reason = "Leak returned after restart") =>
        await WoQa.OkAsync(await ReopenAsync(c, wo, reason), "reopen");

    // ------------------------------------------------------------------------------------------- follow-ups (H8)

    public static Task<HttpResponseMessage> FollowUpAsync(ApiClient c, Guid wo, string? clientId = null, string? title = null, string? description = null, Guid? priorityId = null)
    {
        var id = clientId ?? Op();
        return WithOp(c, id, () => c.PostAsync($"{Base}/{wo}/follow-ups", new { clientId = id, title, description, priorityId }));
    }

    public static async Task<JsonObject> FollowUpOkAsync(ApiClient c, Guid wo, string? clientId = null) =>
        await R6aQa.OkOrCreatedAsync(await FollowUpAsync(c, wo, clientId), "create follow-up");

    public static async Task<JsonObject[]> FollowUpsAsync(ApiClient c, Guid wo) =>
        R5aQa.Items(await R5aQa.OkNodeAsync(await c.GetAsync($"{Base}/{wo}/follow-ups"), "GET follow-ups"));

    public static Task<long> ChildrenAsync(TestDatabase fx, Guid org, Guid parent) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.work_order WHERE parent_work_order_id = @p", ("p", parent));

    // ------------------------------------------------------------------------------------------- retention (H9)

    public static Task<HttpResponseMessage> RetentionAsync(ApiClient c, Guid wo) => c.GetAsync($"{Base}/{wo}/retention");

    public static Task<HttpResponseMessage> HoldAsync(ApiClient c, Guid wo, string reason = "QA claim about this repair") =>
        c.PostAsync("/api/v1/records/holds", new { scopeKind = "record", scopeRecordId = wo, reason });

    // ------------------------------------------------------------------------------------------- labour rates (H10)

    public static Task<HttpResponseMessage> RatesAsync(ApiClient c) => c.GetAsync(LaborRates);

    public static Task<HttpResponseMessage> AddRateAsync(ApiClient c, Guid? roleId, decimal? ratePerHourUsd, DateOnly? effectiveFrom) =>
        c.PostAsync(LaborRates, new { roleId, ratePerHourUsd, effectiveFrom = effectiveFrom?.ToString("yyyy-MM-dd") });

    public static Task<long> RateRowsAsync(TestDatabase fx, Guid org, Guid role) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.labor_rate WHERE role_id = @r", ("r", role));

    // ------------------------------------------------------------------------------------------- rows, audit, notices (H11-H13)

    /// <summary>Every signature row of the order (any subject) as JSON text, in id order.</summary>
    public static Task<string> AllSignaturesAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c,
            "SELECT coalesce(string_agg(to_jsonb(s)::text, ' | ' ORDER BY s.id), '') FROM app.signature s WHERE s.work_order_id = @w", ("w", wo)));

    public static Task<long> SignatureRowsAsync(TestDatabase fx, Guid org, Guid wo, string? state = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.signature WHERE work_order_id = @w AND (@s::text IS NULL OR state = @s)", ("w", wo), ("s", state));

    private const string OnOrder = """
        entity_id = @w
        OR entity_id IN (SELECT id FROM app.work_order_closeout WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.signature WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_addendum WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_correction_request WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.work_order_attachment WHERE work_order_id = @w)
        OR entity_id IN (SELECT id FROM app.time_entry WHERE work_order_id = @w)
        """;

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.CountAsync(org, $"SELECT count(*) FROM audit.audit_event WHERE action = @a AND ({OnOrder})", ("a", action), ("w", wo));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, $"""
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND ({OnOrder})
            """, ("a", action), ("w", wo)));

    /// <summary>Notifications of a type code to a user about the order (or any child record of it).</summary>
    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, Guid user, string type, Guid wo) =>
        fx.CountAsync(org, $"""
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND (n.subject_record_id = @w OR n.subject_record_id IN (
              SELECT id FROM app.work_order_correction_request WHERE work_order_id = @w UNION SELECT id FROM app.work_order_closeout WHERE work_order_id = @w))
            """, ("t", type), ("u", user), ("w", wo));

    /// <summary>A refusal of a status whose body contains every word (case-insensitive).</summary>
    public static async Task<string> RefusedWithAsync(HttpResponseMessage res, HttpStatusCode status, string? code, string what, params string[] words)
    {
        var json = await WoQa.RefusedAsync(res, status, code, what);
        var text = json?.ToJsonString() ?? string.Empty;
        foreach (var w in words) Assert.True(text.Contains(w, StringComparison.OrdinalIgnoreCase), $"{what}: the refusal says '{w}': {text}");
        return text;
    }
}
