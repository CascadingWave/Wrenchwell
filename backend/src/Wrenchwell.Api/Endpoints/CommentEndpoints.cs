using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R5b: one comment service for requests and work orders (Functional Spec Comments v1 section 15; contract F76-F81; QA H1-H8
/// ruled at Gate 3). No DELETE route anywhere: hide is the only removal. The markers name the base permission; site scope (404),
/// the author and window rules, comments.administer, the requester path and the refusal codes are in <see cref="CommentService"/>.
/// The request thread keeps the request marker (requests.view) because the signed-in requester and the Operator read it.
/// </summary>
public static class CommentEndpoints
{
    public static void MapComments(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- threads (C1 / C7)
        api.MapGet("/requests/{id:guid}/comments", async (Guid id, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.ThreadAsync(CommentSubjects.Request, id, ct))).Requires(Areas.Requests, Actions.View);
        api.MapPost("/requests/{id:guid}/comments", async (Guid id, PostCommentRequest? body, CommentService svc, HttpContext http, CancellationToken ct) =>
            Posted(await svc.PostAsync(CommentSubjects.Request, id, body, ct), $"/api/v1/requests/{id}/comments", http)).Requires(Areas.Requests, Actions.View);
        api.MapGet("/work-orders/{id:guid}/comments", async (Guid id, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.ThreadAsync(CommentSubjects.WorkOrder, id, ct))).Requires(Areas.Comments, Actions.View);
        api.MapPost("/work-orders/{id:guid}/comments", async (Guid id, PostCommentRequest? body, CommentService svc, HttpContext http, CancellationToken ct) =>
            Posted(await svc.PostAsync(CommentSubjects.WorkOrder, id, body, ct), $"/api/v1/work-orders/{id}/comments", http)).Requires(Areas.Comments, Actions.Create);

        // ---------------------------------------------------------------- one comment (C2-C5, revisions)
        var c = api.MapGroup("/comments");
        c.MapGet("/mention-candidates", async (string? subjectType, Guid? subjectId, string? q, CommentService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.CandidatesAsync(subjectType, subjectId, q, ct) })).Requires(Areas.Comments, Actions.Create);
        c.MapPost("/attachments", async (HttpContext http, CommentService svc, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) throw new ValidationException("file", "Send the file as a form upload.");
            var form = await http.Request.ReadFormAsync(ct);
            var f = form.Files.GetFile("file") ?? throw new ValidationException("file", "Choose a file.");
            var subjectId = Guid.TryParse(form["subjectId"].ToString(), out var sid) ? sid : (Guid?)null;
            await using var stream = f.OpenReadStream();
            var staged = await svc.StageAsync(form["subjectType"].ToString(), subjectId, new FileUpload(f.FileName, f.ContentType, stream), ct);
            return Results.Created($"/api/v1/comments/attachments/{staged.FileId}", staged);
        }).Requires(Areas.Comments, Actions.Create);
        c.MapGet("/{commentId:guid}/attachments/{attachmentId:guid}/content", async (Guid commentId, Guid attachmentId, HttpContext http, CommentService svc, CancellationToken ct) =>
        {
            var f = await svc.DownloadAsync(commentId, attachmentId, ct);
            // never rendered inline: attachment, no sniffing, and a sandbox if a browser opens it anyway (the R5a order files rule)
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(f.Content, f.ContentType, f.FileName);
        }).Requires(Areas.Comments, Actions.View);
        c.MapPut("/{commentId:guid}", async (Guid commentId, EditCommentRequest? body, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.EditAsync(commentId, body, ct))).Requires(Areas.Comments, Actions.Edit);
        c.MapPost("/{commentId:guid}/visibility", async (Guid commentId, CommentVisibilityRequest? body, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.VisibilityAsync(commentId, body, ct))).Requires(Areas.Comments, Actions.View);
        c.MapPost("/{commentId:guid}/hide", async (Guid commentId, CommentReasonRequest? body, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.HideAsync(commentId, body, ct))).Requires(Areas.Comments, Actions.View);
        c.MapPost("/{commentId:guid}/unhide", async (Guid commentId, CommentReasonRequest? body, CommentService svc, CancellationToken ct) =>
            Results.Ok(await svc.UnhideAsync(commentId, body, ct))).Requires(Areas.Comments, Actions.Administer);
        c.MapGet("/{commentId:guid}/revisions", async (Guid commentId, CommentService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.RevisionsAsync(commentId, ct) })).Requires(Areas.Comments, Actions.View);
    }

    private static IResult Posted((CommentView View, bool Replayed) result, string thread, HttpContext http)
    {
        if (!result.Replayed) return Results.Created($"{thread}/{result.View.Id}", result.View);
        http.Response.Headers[ClientOperationMiddleware.ReplayedHeader] = "true"; // MOB-08: the same client id answers the original
        return Results.Ok(result.View);
    }
}
