using Microsoft.Extensions.Options;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Labels;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R5b: labels (AST-24, PLT-38 on printed output), scan resolve (AST-04 S5/S6, AST-24 S3-S5, AST-05 S3) and the
/// operator and driver badge (PLT-53). Printing needs labels.create; viewing formats, previews and print records needs
/// labels.view; resolving a scanned code needs assets.view. Badge administration needs users.administer (viewing,
/// users.view); badge sign-in is public and answers every unusable badge with the same generic refusal.
/// </summary>
public static class LabelEndpoints
{
    public static void MapLabels(this RouteGroupBuilder api)
    {
        var labels = api.MapGroup("/labels");
        labels.MapGet("/formats", async (LabelService svc, CancellationToken ct) => Results.Ok(await svc.FormatsAsync(ct))).Requires(Areas.Labels, Actions.View);
        labels.MapGet("/candidates", async (string? assetIds, Guid? locationId, bool? includeBelow, bool? showRetired, LabelService svc, CancellationToken ct) =>
            Results.Ok(await svc.CandidatesAsync(new LabelSelection(ParseIds(assetIds), locationId, includeBelow ?? true), showRetired ?? false, ct)))
            .Requires(Areas.Labels, Actions.View);
        labels.MapPost("/preview", async (PreviewRequest req, LabelService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(req, ct)))
            .Requires(Areas.Labels, Actions.View);
        labels.MapPost("/print", async (PrintRequest req, LabelService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(req, ct)))
            .Requires(Areas.Labels, Actions.Create);
        labels.MapGet("/alignment/{formatId:guid}", async (Guid formatId, LabelService svc, CancellationToken ct) =>
            Results.Ok(new { contentType = "text/html; charset=utf-8", content = await svc.AlignmentAsync(formatId, ct) })).Requires(Areas.Labels, Actions.View);
        labels.MapGet("/records", async (string? assetIds, Guid? locationId, LabelService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordsForSelectionAsync(new LabelSelection(ParseIds(assetIds), locationId), ct))).Requires(Areas.Labels, Actions.View);
        labels.MapGet("/assets/{id:guid}", async (Guid id, LabelService svc, CancellationToken ct) => Results.Ok(await svc.RecordsForAssetAsync(id, ct)))
            .Requires(Areas.Labels, Actions.View);

        // Run 7 R3 ONB-R7-3 (RB-10): location labels; locations.view at the location's site is checked in the service (404 outside it)
        labels.MapPost("/locations/preview", async (LocationLabelPreviewRequest req, LocationLabelService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(req, ct)))
            .Requires(Areas.Labels, Actions.View);
        labels.MapPost("/locations/print", async (LocationLabelPrintRequest req, LocationLabelService svc, CancellationToken ct) => Results.Ok(await svc.PrintAsync(req, ct)))
            .Requires(Areas.Labels, Actions.Create);

        api.MapGet("/scan/resolve", async (string? code, LabelService svc, CancellationToken ct) => Results.Ok(await svc.ResolveAsync(code, ct)))
            .Requires(Areas.Assets, Actions.View);

        // ---------- badges (PLT-53) ----------
        var users = api.MapGroup("/users");
        users.MapGet("/{id:guid}/badge", async (Guid id, BadgeService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Users, Actions.View);
        users.MapPost("/{id:guid}/badge", async (Guid id, IssueBadgeRequest req, BadgeService svc, CancellationToken ct) => Results.Ok(await svc.IssueAsync(id, req, ct)))
            .Requires(Areas.Users, Actions.Administer).ReturnsSecret();
        users.MapPost("/{id:guid}/badge/revoke", async (Guid id, RevokeBadgeRequest req, BadgeService svc, CancellationToken ct) => Results.Ok(await svc.RevokeAsync(id, req, ct)))
            .Requires(Areas.Users, Actions.Administer);
        users.MapPost("/{id:guid}/badge/pin", async (Guid id, ResetPinRequest req, BadgeService svc, CancellationToken ct) => Results.Ok(await svc.ResetPinAsync(id, req, ct)))
            .Requires(Areas.Users, Actions.Administer);

        var badge = api.MapGroup("/auth/badge");
        badge.MapPost("/check", async (BadgeCheckRequest req, HttpContext http, BadgeService svc, CancellationToken ct) =>
            BadgeResponse(await svc.CheckAsync(req, http.Connection.RemoteIpAddress, ct), http, null)).Public();
        badge.MapPost("/sign-in", async (BadgeSignInRequest req, HttpContext http, BadgeService svc, IOptions<WebOptions> web, CancellationToken ct) =>
            BadgeResponse(await svc.SignInAsync(req, http.Connection.RemoteIpAddress, ct), http, web.Value)).Public();
    }

    private const string NotRecognised = "We could not sign you in with that badge.";

    private static IResult BadgeResponse(BadgeSignInResult r, HttpContext http, WebOptions? web)
    {
        if (r.Session is { } s && web is not null) IdentityEndpoints.AppendSessionCookie(http, web, s);
        return r.Status switch
        {
            "failed" => Results.Json(new { status = r.Status, attemptsUsed = r.AttemptsUsed, attemptsAllowed = r.AttemptsAllowed, detail = NotRecognised }, statusCode: 401),
            "locked" => Results.Json(new { status = r.Status, lockedUntil = r.LockedUntil, detail = "This badge is locked. Ask a supervisor to unlock it." }, statusCode: 423),
            "rate_limited" => Results.Json(new { status = r.Status, detail = "Too many attempts on this device. Wait a few minutes and try again." }, statusCode: 429),
            "org_inactive" => Results.Json(new { status = r.Status, detail = "This organization is not active. Contact your administrator." }, statusCode: 403),
            _ => Results.Ok(new { status = r.Status, userName = r.UserName, siteNames = r.SiteNames }),
        };
    }

    private static IReadOnlyList<Guid>? ParseIds(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return null;
        var ids = new List<Guid>();
        foreach (var part in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Guid.TryParse(part, out var id)) throw new ValidationException("assetIds", "The asset selection could not be read.");
            ids.Add(id);
        }

        return ids;
    }
}
