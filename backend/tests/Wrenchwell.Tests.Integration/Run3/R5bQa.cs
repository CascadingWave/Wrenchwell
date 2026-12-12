using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Tests.Integration.Infrastructure;

namespace Wrenchwell.Tests.Integration.Run3;

/// <summary>
/// Run 3 round R5b helpers (comments and mentions on requests and work orders: WOM-57, WOM-58, WOM-59, WOM-60, WOM-64, E4-COMMENTS,
/// PEN-13 comment types, PEN-31 AC3). Contract: Runs/Run3/work/dev_scratch/briefs/R5b_contract.md (F76-F82, "Tests") and
/// FunctionalSpec_Wrenchwell_Comments_v1 sections 2-15. Builds on WoQa, Tq (TriageQa), R3bQa, R4aQa, R4bQa. Everything new is reached
/// through HTTP or SQL text, so this project compiles before the round exists (red). Plain static methods.
///
/// Assumptions encoded (QA; the contract fixes the routes, codes and events but not every JSON name - the Developer rules at Gate 3
/// if they differ; each assumption lives here once):
/// H1. Thread (F76): GET /requests/{id}/comments and GET /work-orders/{id}/comments answer {items: [...]} (or a bare array) of comment
///     views {id, body, visibility internal|requester (the M035 stored values), kind, authorKind, authorName, postedAt, status
///     posted|hidden, editCount (or edited true, or editedAt set), afterSeal, hiddenByName, hiddenAt, hideReason, rowVersion,
///     attachments: [{fileId (or id), fileName}]}. A hidden comment's body is absent, null or empty for a caller without
///     comments.administer (staff see "Comment hidden" with who, when and the reason); requester paths never list it (F78).
///     The R3a request view keeps its "comments" array (the R3a tests read it).
/// H2. Post (C1/C7): POST /requests/{id}/comments and POST /work-orders/{id}/comments {id (client UUIDv7; the idempotency key - the
///     same id and payload replays, 200 or 201, one row), body, visibility, mentions: [{kind user|role, id}], attachmentIds: [file ids],
///     confirmSafety} answer 201 with the view. No visibility = internal for staff (R-11; the R3a requester default stays requester).
/// H3. Comment files (F81): staged upload POST /comments/attachments (multipart "file" plus form fields subjectType and subjectId)
///     answers 201 {fileId (or id)}; the id is then sent in attachmentIds. HEIC/WebP 415 or 422 with the D6 message; content not
///     matching the name 415 or 422; nothing stored for a refused file. The contract leaves upload-then-post vs multipart post to
///     the builder: this is the QA pick, one helper (<see cref="UploadAsync"/>).
/// H4. Edit (C2): PUT /comments/{commentId} {body, rowVersion, mentions?} answers 200 with the view. Refusals: not the author 403;
///     past the window 409 edit_window_closed; after_seal 409 comment_sealed_edit; hidden 409 comment_hidden; stale rowVersion 412
///     row_version_conflict; another organization 404.
/// H5. Visibility (C3): POST /comments/{commentId}/visibility {visibility "requester", confirmSafety, rowVersion} answers 200; the reverse
///     (to internal) 409 or 422 and nothing changes; a subject without a requester 422 visibility_requires_requester; a safety-flagged
///     subject without confirmSafety true 422 (any code), nothing stored.
/// H6. Hide/unhide (C4/C5): POST /comments/{commentId}/hide and /unhide {reason, rowVersion} answer 200; a blank reason 422 with a field
///     error on "reason"; not permitted 403.
/// H7. Revisions: GET /comments/{commentId}/revisions answers {items: [{version, priorBody, editedBy or editedByName, editedAt}]} (or a
///     bare array) to comments.administer and Auditor; 403 to others; 404 across organizations.
/// H8. Mention candidates (F77): GET /comments/mention-candidates?subjectType=work_order|request&amp;subjectId=&amp;q= answers {items:
///     [{kind user|role, id, name (or displayName)}]} (or a bare array); fewer than 2 characters answers an empty list or 422.
///     Refused mention: 422 code mention_not_allowed with the one message <see cref="MentionMessage"/> (an id of organization B may
///     answer 404 instead; never its name).
/// H9. Notices (F79): types comment_mentioned, comment_on_assigned, comment_requester_visible, comment_requester_reply, comment_safety;
///     app.notification.subject_record_id is the subject (order or request) or the comment id - both are counted.
/// H10. Tables: app.comment_revision (comment_id, version, prior_body, edited_by, edited_at), app.comment_mention (comment_id, kind,
///     user_id, source_role_id, notified_at), app.comment_attachment (comment_id, file_id, label).
/// H11. Closing an order arrives in R6: the sealed-record tests close the order with a test setup statement (status closed,
///     last_closed_at, row_version + 1), as R5a's FailedStepFollowUpTests do.
/// H12. The edit window counts from posting: a test makes a comment "older" by moving occurred_at, recorded_at and created_at back with
///     triggers off (superuser, row_version + 1); occurred_at is an immutable key for the application by design.
/// Audit events (contract, spec 5): comments.comment.{posted, edited, visibility_changed, hidden, unhidden, mention_notified} counted on
/// the comment id (entity) or, where noted, on the subject.
/// </summary>
public static class R5bQa
{
    public const string Requests = "/api/v1/requests";
    public const string WorkOrders = WoQa.Base;
    public const string Comments = "/api/v1/comments";

    public const string InternalVis = "internal";
    public const string Visible = "requester";

    public const string Posted = "comments.comment.posted";
    public const string Edited = "comments.comment.edited";
    public const string VisibilityChanged = "comments.comment.visibility_changed";
    public const string HiddenEvent = "comments.comment.hidden";
    public const string UnhiddenEvent = "comments.comment.unhidden";
    public const string MentionNotified = "comments.comment.mention_notified";

    public const string NoticeMentioned = "comment_mentioned";
    public const string NoticeOnAssigned = "comment_on_assigned";
    public const string NoticeRequesterVisible = "comment_requester_visible";
    public const string NoticeRequesterReply = "comment_requester_reply";
    public const string NoticeSafety = "comment_safety";

    public const string MentionNotAllowed = "mention_not_allowed";
    public const string MentionMessage = "One or more people you mentioned cannot be notified about this record";
    public const string EditWindowClosed = "edit_window_closed";
    public const string SealedEdit = "comment_sealed_edit";
    public const string CommentHidden = "comment_hidden";
    public const string NeedsRequester = "visibility_requires_requester";
    public const string SealedNote = "Comments do not change the record. To correct it, add an addendum.";

    public const int EditWindowMinutes = 15; // the platform default (rule data comments.edit_window_minutes); tests step past it

    // ------------------------------------------------------------------------------------------- subjects

    public static string Thread(string subjectType, Guid subject) => subjectType == "request" ? $"{Requests}/{subject}/comments" : $"{WorkOrders}/{subject}/comments";

    public static string WoThread(Guid wo) => Thread("work_order", wo);

    public static string RqThread(Guid request) => Thread("request", request);

    /// <summary>An Approved order on the plain asset at site 1 (no request link, so no requester).</summary>
    public static async Task<Guid> OrderAsync(TestDatabase fx, WoQa.Ctx x, string title = "Replace seal on transfer pump 2") =>
        (await WoQa.OrderInAsync(fx, x, "approved", WoQa.NewWo(x, title: title, type: x.TypeCorrective, description: "Seal leaking at drive end"))).Id;

    /// <summary>An Approved order assigned to <paramref name="assignee"/>.</summary>
    public static async Task<Guid> AssignedOrderAsync(TestDatabase fx, WoQa.Ctx x, Guid assignee, string title = "Replace seal on transfer pump 2")
    {
        var wo = await OrderAsync(fx, x, title);
        await R3bQa.AssignOkAsync(x.Admin, wo, [assignee], ack: true, reason: "QA set-up");
        return wo;
    }

    /// <summary>H11: moves an order to Closed with a test setup statement (the close transition and closeout are R6).</summary>
    public static Task CloseInDbAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ExecAsync(c, "UPDATE app.work_order SET status = 'closed', last_closed_at = now(), row_version = row_version + 1 WHERE id = @w", ("w", wo)), commit: true);

    // ------------------------------------------------------------------------------------------- posting (H2, H3)

    public static object Mention(string kind, Guid id) => new { kind, id };

    public static Dictionary<string, object?> PostBody(string body, string? visibility = InternalVis, object[]? mentions = null, Guid[]? attachmentIds = null, Guid? id = null,
        bool? confirmSafety = null) => new()
    {
        ["id"] = id,
        ["body"] = body,
        ["visibility"] = visibility,
        ["mentions"] = mentions ?? [],
        ["attachmentIds"] = attachmentIds ?? [],
        ["confirmSafety"] = confirmSafety,
    };

    public static Task<HttpResponseMessage> PostAsync(ApiClient c, string subjectType, Guid subject, Dictionary<string, object?> body) =>
        c.PostAsync(Thread(subjectType, subject), body);

    public static Task<HttpResponseMessage> PostWoAsync(ApiClient c, Guid wo, string body, string? visibility = InternalVis, object[]? mentions = null, Guid[]? attachmentIds = null,
        Guid? id = null, bool? confirmSafety = null) =>
        c.PostAsync(WoThread(wo), PostBody(body, visibility, mentions, attachmentIds, id, confirmSafety));

    public static Task<HttpResponseMessage> PostRqAsync(ApiClient c, Guid request, string body, string? visibility = InternalVis, object[]? mentions = null, bool? confirmSafety = null) =>
        c.PostAsync(RqThread(request), PostBody(body, visibility, mentions, confirmSafety: confirmSafety));

    public static async Task<JsonObject> CreatedAsync(HttpResponseMessage res, string what)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, $"{what}: expected 201, got {(int)res.StatusCode}: {text}");
        return (JsonNode.Parse(text) as JsonObject)!;
    }

    public static async Task<Guid> PostWoOkAsync(ApiClient c, Guid wo, string body, string? visibility = InternalVis, object[]? mentions = null, Guid[]? attachmentIds = null,
        bool? confirmSafety = null) =>
        WoQa.Id(await CreatedAsync(await PostWoAsync(c, wo, body, visibility, mentions, attachmentIds, confirmSafety: confirmSafety), $"post {visibility ?? "default"} comment on the order"));

    public static async Task<Guid> PostRqOkAsync(ApiClient c, Guid request, string body, string? visibility = InternalVis, bool? confirmSafety = null) =>
        WoQa.Id(await CreatedAsync(await PostRqAsync(c, request, body, visibility, confirmSafety: confirmSafety), $"post {visibility ?? "default"} comment on the request"));

    /// <summary>H3: the staged comment file upload; answers the raw response.</summary>
    public static Task<HttpResponseMessage> UploadAsync(ApiClient c, string subjectType, Guid subject, byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        form.Add(new StringContent(subjectType), "subjectType");
        form.Add(new StringContent(subject.ToString()), "subjectId");
        return c.SendAsync(HttpMethod.Post, $"{Comments}/attachments", form);
    }

    public static async Task<Guid> UploadOkAsync(ApiClient c, string subjectType, Guid subject, byte[] bytes, string fileName, string contentType)
    {
        var json = await CreatedAsync(await UploadAsync(c, subjectType, subject, bytes, fileName, contentType), "upload comment file");
        return Guid.Parse((string?)json["fileId"] ?? (string)json["id"]!);
    }

    // ------------------------------------------------------------------------------------------- reading (H1, H7, H8)

    public static JsonObject[] Items(JsonNode? node)
    {
        var arr = node switch
        {
            JsonArray a => a,
            JsonObject o => (o["items"] ?? o["comments"]) as JsonArray,
            _ => null,
        };
        return arr is null ? [] : [.. arr.Where(n => n is JsonObject).Select(n => n!.AsObject())];
    }

    public static Task<HttpResponseMessage> ThreadAsync(ApiClient c, string subjectType, Guid subject) => c.GetAsync(Thread(subjectType, subject));

    public static async Task<JsonObject[]> ThreadOkAsync(ApiClient c, string subjectType, Guid subject)
    {
        var res = await ThreadAsync(c, subjectType, subject);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"GET {subjectType} thread: expected 200, got {(int)res.StatusCode}: {text}");
        return Items(JsonNode.Parse(text));
    }

    public static Task<JsonObject[]> WoThreadOkAsync(ApiClient c, Guid wo) => ThreadOkAsync(c, "work_order", wo);

    public static Task<JsonObject[]> RqThreadOkAsync(ApiClient c, Guid request) => ThreadOkAsync(c, "request", request);

    public static JsonObject? Find(JsonObject[] thread, Guid comment) => thread.FirstOrDefault(c => (string?)c["id"] == comment.ToString());

    public static bool IsHidden(JsonObject c) => (string?)c["status"] == "hidden" || ((bool?)c["hidden"] ?? false);

    public static bool IsEdited(JsonObject c) => ((int?)c["editCount"] ?? 0) > 0 || ((bool?)c["edited"] ?? false) || c["editedAt"] is JsonValue;

    public static Task<HttpResponseMessage> RevisionsAsync(ApiClient c, Guid comment) => c.GetAsync($"{Comments}/{comment}/revisions");

    public static Task<HttpResponseMessage> CandidatesAsync(ApiClient c, string subjectType, Guid subject, string q) =>
        c.GetAsync($"{Comments}/mention-candidates?subjectType={subjectType}&subjectId={subject}&q={Uri.EscapeDataString(q)}");

    /// <summary>The candidate ids (users and roles) of the typeahead; an empty list for a 422 on a too-short query.</summary>
    public static async Task<(Guid Id, string Kind, string Name)[]> CandidatesOkAsync(ApiClient c, string subjectType, Guid subject, string q)
    {
        var res = await CandidatesAsync(c, subjectType, subject, q);
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"mention candidates '{q}': expected 200, got {(int)res.StatusCode}: {text}");
        return [.. Items(JsonNode.Parse(text)).Select(o => (Guid.Parse((string)o["id"]!), (string?)o["kind"] ?? "user", (string?)o["name"] ?? (string?)o["displayName"] ?? string.Empty))];
    }

    // ------------------------------------------------------------------------------------------- actions (H4-H6)

    public static Task<int> CommentRvAsync(TestDatabase fx, Guid org, Guid comment) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<int>(c, "SELECT coalesce((SELECT row_version FROM app.comment WHERE id = @c), 0)", ("c", comment)));

    public static async Task<HttpResponseMessage> EditAsync(TestDatabase fx, Guid org, ApiClient c, Guid comment, string body, int? rowVersion = null, object[]? mentions = null) =>
        await c.PutAsync($"{Comments}/{comment}", new { body, rowVersion = rowVersion ?? await CommentRvAsync(fx, org, comment), mentions = mentions ?? [] });

    public static async Task<HttpResponseMessage> VisibilityAsync(TestDatabase fx, Guid org, ApiClient c, Guid comment, string visibility = Visible, bool? confirmSafety = null) =>
        await c.PostAsync($"{Comments}/{comment}/visibility", new { visibility, confirmSafety, rowVersion = await CommentRvAsync(fx, org, comment) });

    public static async Task<HttpResponseMessage> HideAsync(TestDatabase fx, Guid org, ApiClient c, Guid comment, string? reason = "Contained personal contact details") =>
        await c.PostAsync($"{Comments}/{comment}/hide", new { reason, rowVersion = await CommentRvAsync(fx, org, comment) });

    public static async Task<HttpResponseMessage> UnhideAsync(TestDatabase fx, Guid org, ApiClient c, Guid comment, string? reason = "Hidden by mistake") =>
        await c.PostAsync($"{Comments}/{comment}/unhide", new { reason, rowVersion = await CommentRvAsync(fx, org, comment) });

    /// <summary>H12: makes a comment <paramref name="minutes"/> older (occurred_at, recorded_at, created_at; triggers off; row_version + 1).</summary>
    public static Task<int> AgeAsync(TestDatabase fx, Guid comment, int minutes) =>
        fx.SuperExecWithoutTriggersAsync("""
            UPDATE app.comment SET occurred_at = occurred_at - make_interval(mins => @m), recorded_at = recorded_at - make_interval(mins => @m),
                created_at = created_at - make_interval(mins => @m), row_version = row_version + 1
            WHERE id = @c
            """, ("m", minutes), ("c", comment));

    // ------------------------------------------------------------------------------------------- rows

    /// <summary>"body|status|visibility|edit_count|after_seal|row_version" of a comment row ('' when absent).</summary>
    public static Task<string> RowAsync(TestDatabase fx, Guid org, Guid comment) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce((SELECT body || '|' || status || '|' || visibility || '|' || edit_count || '|' || after_seal::text || '|' || row_version
            FROM app.comment WHERE id = @c), '')
            """, ("c", comment)));

    public static async Task<string[]> RowPartsAsync(TestDatabase fx, Guid org, Guid comment) => (await RowAsync(fx, org, comment)).Split('|');

    public static Task<long> RowsOnAsync(TestDatabase fx, Guid org, Guid subject, string? visibility = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment WHERE subject_id = @s AND (@v::text IS NULL OR visibility = @v)", ("s", subject), ("v", visibility));

    public static Task<long> RevisionRowsAsync(TestDatabase fx, Guid org, Guid comment) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment_revision WHERE comment_id = @c", ("c", comment));

    public static Task<long> MentionRowsAsync(TestDatabase fx, Guid org, Guid comment, Guid? user = null) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment_mention WHERE comment_id = @c AND (@u::uuid IS NULL OR user_id = @u)", ("c", comment), ("u", user));

    public static Task<long> AttachmentRowsAsync(TestDatabase fx, Guid org, Guid comment) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment_attachment WHERE comment_id = @c", ("c", comment));

    public static Task<long> AttachmentRowsOnAsync(TestDatabase fx, Guid org, Guid subject) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.comment_attachment a JOIN app.comment c ON c.org_id = a.org_id AND c.id = a.comment_id WHERE c.subject_id = @s", ("s", subject));

    public static Task<long> AuditAsync(TestDatabase fx, Guid org, string action, Guid comment) =>
        fx.CountAsync(org, "SELECT count(*) FROM audit.audit_event WHERE action = @a AND entity_id = @e", ("a", action), ("e", comment));

    /// <summary>Audit events of an action on any comment of the subject (entity the comment) or on the subject itself.</summary>
    public static Task<long> AuditOnSubjectAsync(TestDatabase fx, Guid org, string action, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM audit.audit_event WHERE action = @a AND (entity_id = @s OR entity_id IN (SELECT id FROM app.comment WHERE subject_id = @s))
            """, ("a", action), ("s", subject));

    public static Task<string> AuditTextAsync(TestDatabase fx, Guid org, string action, Guid comment) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(coalesce(old_value::text, '') || ' ' || coalesce(new_value::text, '') || ' ' || coalesce(reason, ''), ' | '), '')
            FROM audit.audit_event WHERE action = @a AND entity_id = @e
            """, ("a", action), ("e", comment)));

    // ------------------------------------------------------------------------------------------- notices (H9)

    /// <summary>Notifications of a type to a user about the subject or any comment of it.</summary>
    public static Task<long> NoticesAsync(TestDatabase fx, Guid org, string type, Guid user, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND n.recipient_user_id = @u AND (n.subject_record_id = @s OR n.subject_record_id IN (SELECT id FROM app.comment WHERE subject_id = @s))
            """, ("t", type), ("u", user), ("s", subject));

    /// <summary>Notifications of any comment_* type to a user about the subject or its comments.</summary>
    public static Task<long> AnyCommentNoticesAsync(TestDatabase fx, Guid org, Guid user, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code LIKE 'comment%' AND n.recipient_user_id = @u AND (n.subject_record_id = @s OR n.subject_record_id IN (SELECT id FROM app.comment WHERE subject_id = @s))
            """, ("u", user), ("s", subject));

    /// <summary>Notifications of a type about the subject (any recipient).</summary>
    public static Task<long> NoticesOfTypeAsync(TestDatabase fx, Guid org, string type, Guid subject) =>
        fx.CountAsync(org, """
            SELECT count(*) FROM app.notification n JOIN platform.notification_type t ON t.id = n.notification_type_id
            WHERE t.code = @t AND (n.subject_record_id = @s OR n.subject_record_id IN (SELECT id FROM app.comment WHERE subject_id = @s))
            """, ("t", type), ("s", subject));

    /// <summary>Notification rows (subject or body) containing the text.</summary>
    public static Task<long> NoticesContainingAsync(TestDatabase fx, Guid org, string text) =>
        fx.CountAsync(org, "SELECT count(*) FROM app.notification WHERE coalesce(body, '') ILIKE '%' || @s || '%' OR coalesce(subject, '') ILIKE '%' || @s || '%'", ("s", text));

    /// <summary>Delivers the organization's outbox (made due, one delivery run).</summary>
    public static async Task DeliverAsync(TestDatabase fx, Guid org)
    {
        await fx.MakeOutboxDueAsync(org);
        await fx.DeliverAsync(org);
    }

    // ------------------------------------------------------------------------------------------- users

    /// <summary>A user without a session (mention targets that never sign in): baseline role, sites (none = all sites); returns the id.</summary>
    public static Task<Guid> PlainUserAsync(TestDatabase fx, WoQa.Ctx x, string role, string name, params Guid[] sites) =>
        fx.CreateUserAsync(x.Org, name, $"{Guid.NewGuid():N}"[..20] + $"@{x.O.Org.Code}.test", WoQa.Roles(role), sites.Length == 0 ? null : sites);

    public static Task<Guid> RoleIdAsync(TestDatabase fx, Guid org, string roleName) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<Guid>(c, "SELECT id FROM app.role WHERE name = @n ORDER BY created_at LIMIT 1", ("n", roleName)));

    // ------------------------------------------------------------------------------------------- sealed record checks (WOM-64)

    /// <summary>The whole work order row as JSON text (what a comment must never touch).</summary>
    public static Task<string> OrderRowAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, "SELECT to_jsonb(w)::text FROM app.work_order w WHERE id = @w", ("w", wo)));

    /// <summary>Every signature row of the order and its steps as JSON text, in id order.</summary>
    public static Task<string> SignaturesAsync(TestDatabase fx, Guid org, Guid wo) =>
        fx.AsAppAsync(org, c => Sql.ScalarAsync<string>(c, """
            SELECT coalesce(string_agg(to_jsonb(s)::text, ' | ' ORDER BY s.id), '') FROM app.signature s
            WHERE s.subject_id = @w OR s.subject_id IN (SELECT id FROM app.work_order_step WHERE work_order_id = @w)
            """, ("w", wo)));

    /// <summary>The organization's audit chain verification result ("intact" or "break_found").</summary>
    public static async Task<string> ChainAsync(TestDatabase fx, Guid org) =>
        (await fx.RunAsync(org, sp => sp.GetRequiredService<AuditChainService>().VerifyAsync())).Result;

    public static async Task<string> BodyAsync(HttpResponseMessage res) => await res.Content.ReadAsStringAsync();
}
