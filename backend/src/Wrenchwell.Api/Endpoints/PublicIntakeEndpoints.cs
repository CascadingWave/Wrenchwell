using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 3 R2a public intake (Functional Spec Requests v1 sections 7 and 16; contract section 3 "Public", F21 to F29, SF-19).
/// Every route is anonymous (<c>.Public()</c>) and carries the rate policy public-intake (per client address and per link,
/// values from rule set requests.intake). The platform CSRF double-submit check applies to the POSTs (F23). The link token
/// travels in the route, so the request log and the denied-access record print the route template only.
/// </summary>
public static class PublicIntakeEndpoints
{
    public static void MapPublicIntake(this RouteGroupBuilder api)
    {
        var pub = api.MapGroup("/public");

        pub.MapGet("/intake/{token}/form", async (string token, PublicIntakeService svc, CancellationToken ct) => Results.Ok(await svc.FormAsync(token, ct)))
            .Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        pub.MapPost("/intake/{token}/requests", async (string token, PublicSubmission req, PublicIntakeService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
        {
            try
            {
                var code = await svc.SubmitAsync(token, req, PublicBaseStrict(http, cfg), ct);
                // 201 with the reference code only (spec 16); the same form token again answers the same body (F22)
                return Results.Json(new { referenceCode = RequestReferenceCodes.Display(code) }, statusCode: StatusCodes.Status201Created);
            }
            catch (IntakeLimitException e)
            {
                http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(e.RetryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                throw;
            }
        }).Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        pub.MapPost("/intake/{token}/attachments", async (string token, HttpContext http, PublicIntakeService svc, CancellationToken ct) =>
        {
            // Run 7 fix round 3 FR-R7-8 (CSE-R7-G4-09, review item 3): the body is bounded BEFORE anything is read or the form token is
            // checked: the link of the path token is resolved first (an unknown or closed link gets its usual refusal), then its
            // organization's own intake.max_photo_mb (capped at 50 MB) plus 1 MB of form overhead. Above it: 413, nothing buffered or stored;
            // a body without a length is cut at the same bound while the form is read.
            var limit = await svc.UploadBodyLimitAsync(token, ct);
            if (http.Request.ContentLength is long length && length > limit) throw UploadTooLarge(limit);
            if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = limit;
            string? formToken = null;
            IFormFile? file = null;
            if (http.Request.HasFormContentType)
            {
                http.Features.Set<Microsoft.AspNetCore.Http.Features.IFormFeature>(new Microsoft.AspNetCore.Http.Features.FormFeature(http.Request,
                    new Microsoft.AspNetCore.Http.Features.FormOptions { MultipartBodyLengthLimit = limit }));
                IFormCollection form;
                try
                {
                    form = await http.Request.ReadFormAsync(ct);
                }
                catch (Microsoft.AspNetCore.Http.BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
                {
                    throw UploadTooLarge(limit);
                }
                catch (InvalidDataException e)
                {
                    // review item 3: 413 only when the body is really over the bound (the multipart length limit); any other unreadable
                    // multipart body (bad boundary, too many values, a broken section) is a 400
                    // only the multipart BODY length limit means "too large" (the headers length limit is a malformed section)
                    if (e.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase)) throw UploadTooLarge(limit);
                    throw UploadMalformed();
                }
                catch (IOException)
                {
                    throw UploadMalformed(); // a body that ends in the middle of a section
                }

                formToken = form["formToken"].ToString();
                file = form.Files.GetFile("file");
            }

            await using var content = file?.OpenReadStream() ?? Stream.Null;
            var id = await svc.AttachAsync(token, formToken, content, ct);
            return Results.Json(new { attachmentId = id }, statusCode: StatusCodes.Status201Created);
        }).Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        pub.MapGet("/intake/{token}/assets/{code}", async (string token, string code, PublicIntakeService svc, CancellationToken ct) => Results.Ok(await svc.AssetAsync(token, code, ct)))
            .Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        pub.MapPost("/requests/confirm", async (ConfirmBody body, PublicIntakeService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
            Results.Ok(await svc.ConfirmAsync(body.Token, PublicBaseStrict(http, cfg), ct))).Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        pub.MapPost("/requests/status", async (StatusBody body, PublicIntakeService svc, CancellationToken ct) => Results.Ok(await svc.StatusAsync(body.Code, body.Token, ct)))
            .Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);

        // R3a (F45, F40): the contact's reply (T9) and withdraw (T19) by code and token; the status link sent again by code only
        pub.MapPost("/requests/status/reply", async (PublicReplyBody body, PublicIntakeService svc, CancellationToken ct) => Results.Ok(await svc.ReplyAsync(body, ct)))
            .Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);
        pub.MapPost("/requests/status/withdraw", async (StatusBody body, PublicIntakeService svc, CancellationToken ct) => Results.Ok(await svc.WithdrawAsync(body, ct)))
            .Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);
        // R3b carry-in: {code, email}; a body of the wrong shape is a miss like any other (the same 202), never a hint
        pub.MapPost("/requests/status/resend", async (System.Text.Json.Nodes.JsonObject? raw, PublicIntakeService svc, HttpContext http, IConfiguration cfg, CancellationToken ct) =>
        {
            static string? Text(System.Text.Json.Nodes.JsonObject? o, string key) =>
                o?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            await svc.ResendAsync(new ResendBody(Text(raw, "code"), Text(raw, "email")), PublicBaseStrict(http, cfg), ct);
            return Results.Json(new { message = RequestCodes.ResendText }, statusCode: StatusCodes.Status202Accepted);
        }).Public().RequireRateLimiting(RequestLimits.PublicIntakePolicy);
    }

    /// <summary>CO-R7-14 (CSE-18): the 503 code of an anonymous public intake route on an installation without Notifications:PublicBaseUrl.</summary>
    public const string PublicBaseNotConfiguredCode = "public_base_url_not_configured";

    /// <summary>
    /// CO-R7-14 (CSE-18, RS): the link base of the ANONYMOUS routes (submit, confirm, status resend), whose links are emailed. It never comes
    /// from a header the caller controls outside Development: without Notifications:PublicBaseUrl the route fails closed (503
    /// public_base_url_not_configured) before anything is stored, a token is consumed or a mail is queued. Development (local dev, demo
    /// stack, E2E) keeps the request-host fallback.
    /// </summary>
    public static string PublicBaseStrict(HttpContext http, IConfiguration cfg)
    {
        // code review round 1 (10): only an absolute http(s) address counts as set; blank or relative is treated as not set (fail closed)
        if (cfg["Notifications:PublicBaseUrl"] is { } b && Uri.TryCreate(b.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
            return b.Trim().TrimEnd('/');
        if (http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()) return $"{http.Request.Scheme}://{http.Request.Host}";
        throw new SharedKernel.CodedException(StatusCodes.Status503ServiceUnavailable, PublicBaseNotConfiguredCode, "This installation is not ready to receive public reports.");
    }

    /// <summary>
    /// The installation's public address (Notifications:PublicBaseUrl, the licensee's own host), else this request's. Used by the
    /// AUTHENTICATED link routes only (the administrator sees the link); the anonymous routes use <see cref="PublicBaseStrict"/>.
    /// </summary>
    public static string PublicBase(HttpContext http, IConfiguration cfg) =>
        cfg["Notifications:PublicBaseUrl"] is { Length: > 0 } b ? b.TrimEnd('/') : $"{http.Request.Scheme}://{http.Request.Host}";

    /// <summary>Run 7 fix round 3 FR-R7-8: an anonymous upload body above the platform bound (413, the photo size refusal code).</summary>
    /// <summary>Review item 3: the code of an anonymous upload whose multipart body cannot be read (400).</summary>
    public const string UploadMalformedCode = "upload_malformed";

    private static SharedKernel.CodedException UploadMalformed() =>
        new(StatusCodes.Status400BadRequest, UploadMalformedCode, "The photo could not be read. Choose the photo again.");

    private static SharedKernel.CodedException UploadTooLarge(long limit) =>
        new(StatusCodes.Status413PayloadTooLarge, RequestCodes.AttachmentTooLarge,
            $"Each photo can be at most {(limit - PublicIntakeService.UploadOverheadBytes) / PublicIntakeService.BytesPerMegabyte} MB. Choose a smaller photo.");
}
