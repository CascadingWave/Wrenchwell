using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R6c identity and access: service accounts and API keys (PLT-20), teams with members, role grants and address
/// ranges (PLT-18, PLT-19), qualification types and records with the assignment hook (PLT-18), delegation (PLT-17),
/// person address ranges (PLT-19) and password reset by email (PLT-21). No DELETE route: records are revoked, retired
/// or deactivated. Reset links carry their token in the path, never a query string.
/// </summary>
public static class IdentityAccessEndpoints
{
    public static void MapIdentityAccess(this RouteGroupBuilder api)
    {
        // ---------- service accounts and keys ----------
        var sa = api.MapGroup("/service-accounts");
        sa.MapGet("/", async ([AsParameters] IdentityEndpoints.PageQuery q, ServiceAccountService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new PageRequest(q.Page ?? 1, q.PageSize ?? 25, q.Search, q.Status, q.Sort, q.Dir), ct))).Requires(Areas.ServiceAccounts, Actions.View);
        sa.MapGet("/scopes", async (ServiceAccountService svc, CancellationToken ct) => Results.Ok(await svc.AvailableScopesAsync(ct))).Requires(Areas.ServiceAccounts, Actions.View);
        sa.MapGet("/{id:guid}", async (Guid id, ServiceAccountService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.ServiceAccounts, Actions.View);
        sa.MapPost("/", async (SaveServiceAccount req, ServiceAccountService svc, CancellationToken ct) =>
            Results.Created((string?)null, new { id = await svc.SaveAsync(null, req, ct) })).Requires(Areas.ServiceAccounts, Actions.Create);
        sa.MapPut("/{id:guid}", async (Guid id, SaveServiceAccount req, ServiceAccountService svc, CancellationToken ct) =>
            Results.Ok(new { id = await svc.SaveAsync(id, req, ct) })).Requires(Areas.ServiceAccounts, Actions.Edit);
        sa.MapPost("/{id:guid}/disable", async (Guid id, ReasonRequest req, ServiceAccountService svc, CancellationToken ct) =>
        {
            await svc.SetStatusAsync(id, false, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.ServiceAccounts, Actions.Administer);
        sa.MapPost("/{id:guid}/enable", async (Guid id, ReasonRequest req, ServiceAccountService svc, CancellationToken ct) =>
        {
            await svc.SetStatusAsync(id, true, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.ServiceAccounts, Actions.Administer);
        sa.MapPost("/{id:guid}/keys", async (Guid id, CreateApiKey req, ServiceAccountService svc, HttpContext http, CancellationToken ct) =>
        {
            // the one response that carries a key value: never cached by a browser or proxy
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await svc.CreateKeyAsync(id, req, ct));
        }).Requires(Areas.ServiceAccounts, Actions.Administer).ReturnsSecret();
        sa.MapPost("/{id:guid}/keys/{keyId:guid}/revoke", async (Guid id, Guid keyId, ReasonRequest req, ServiceAccountService svc, CancellationToken ct) =>
        {
            await svc.RevokeKeyAsync(id, keyId, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.ServiceAccounts, Actions.Administer);

        // ---------- teams ----------
        var teams = api.MapGroup("/teams");
        teams.MapGet("/", async ([AsParameters] IdentityEndpoints.PageQuery q, TeamService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(new PageRequest(q.Page ?? 1, q.PageSize ?? 25, q.Search, q.Status, q.Sort, q.Dir), ct))).Requires(Areas.Teams, Actions.View);
        teams.MapGet("/{id:guid}", async (Guid id, TeamService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Teams, Actions.View);
        teams.MapPost("/", async (SaveTeam req, TeamService svc, CancellationToken ct) => Results.Created((string?)null, new { id = await svc.SaveAsync(null, req, ct) }))
            .Requires(Areas.Teams, Actions.Create);
        teams.MapPut("/{id:guid}", async (Guid id, SaveTeam req, TeamService svc, CancellationToken ct) => Results.Ok(new { id = await svc.SaveAsync(id, req, ct) }))
            .Requires(Areas.Teams, Actions.Edit);
        teams.MapPost("/{id:guid}/retire", async (Guid id, ReasonRequest req, TeamService svc, CancellationToken ct) =>
        {
            await svc.RetireAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Teams, Actions.Administer);
        teams.MapPost("/{id:guid}/members", async (Guid id, AddTeamMember req, TeamService svc, CancellationToken ct) => Results.Ok(await svc.AddMemberWithWarningsAsync(id, req, ct)))
            .Requires(Areas.Teams, Actions.Edit);
        teams.MapPost("/{id:guid}/members/{memberId:guid}/remove", async (Guid id, Guid memberId, TeamService svc, CancellationToken ct) =>
        {
            await svc.RemoveMemberAsync(id, memberId, ct);
            return Results.NoContent();
        }).Requires(Areas.Teams, Actions.Edit);
        teams.MapPost("/{id:guid}/roles", async (Guid id, AssignTeamRole req, TeamService svc, CancellationToken ct) => Results.Ok(await svc.AssignRoleWithWarningsAsync(id, req, ct)))
            .Requires(Areas.Users, Actions.Administer);
        teams.MapPost("/{id:guid}/roles/{grantId:guid}/revoke", async (Guid id, Guid grantId, ReasonRequest req, TeamService svc, CancellationToken ct) =>
        {
            await svc.RevokeRoleAsync(id, grantId, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);
        teams.MapPost("/{id:guid}/ip-ranges", async (Guid id, AddIpRange req, IpAllowListService svc, CancellationToken ct) => Results.Ok(new { id = await svc.AddAsync(null, id, req, ct) }))
            .Requires(Areas.Users, Actions.Administer);

        // ---------- person address ranges (PLT-19) ----------
        api.MapGet("/users/{id:guid}/ip-ranges", async (Guid id, IpAllowListService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(id, null, ct)))
            .Requires(Areas.Users, Actions.View);
        api.MapPost("/users/{id:guid}/ip-ranges", async (Guid id, AddIpRange req, IpAllowListService svc, CancellationToken ct) => Results.Ok(new { id = await svc.AddAsync(id, null, req, ct) }))
            .Requires(Areas.Users, Actions.Administer);
        api.MapPost("/ip-ranges/{id:guid}/deactivate", async (Guid id, IpAllowListService svc, CancellationToken ct) =>
        {
            await svc.DeactivateAsync(id, ct);
            return Results.NoContent();
        }).Requires(Areas.Users, Actions.Administer);

        // ---------- qualifications ----------
        var types = api.MapGroup("/qualification-types");
        types.MapGet("/", async (string? status, QualificationService svc, CancellationToken ct) => Results.Ok(await svc.TypesAsync(status, ct))).Requires(Areas.Qualifications, Actions.View);
        types.MapPost("/", async (SaveQualificationType req, QualificationService svc, CancellationToken ct) => Results.Created((string?)null, new { id = await svc.SaveTypeAsync(null, req, ct) }))
            .Requires(Areas.Qualifications, Actions.Administer);
        types.MapPut("/{id:guid}", async (Guid id, SaveQualificationType req, QualificationService svc, CancellationToken ct) => Results.Ok(new { id = await svc.SaveTypeAsync(id, req, ct) }))
            .Requires(Areas.Qualifications, Actions.Administer);
        types.MapPost("/{id:guid}/deactivate", async (Guid id, QualificationService svc, CancellationToken ct) =>
        {
            await svc.SetTypeStatusAsync(id, false, ct);
            return Results.NoContent();
        }).Requires(Areas.Qualifications, Actions.Administer);
        types.MapPost("/{id:guid}/reactivate", async (Guid id, QualificationService svc, CancellationToken ct) =>
        {
            await svc.SetTypeStatusAsync(id, true, ct);
            return Results.NoContent();
        }).Requires(Areas.Qualifications, Actions.Administer);

        // R3b WOM-11-AC3 / spec 7.3: a person reads their own qualifications and expiry dates; anyone else's needs qualifications.view
        api.MapGet("/users/{id:guid}/qualifications", async (Guid id, QualificationService svc, Wrenchwell.SharedKernel.ActorContext actor, IAccessEvaluator access,
            CancellationToken ct) =>
        {
            var own = actor.ActorKind == Wrenchwell.SharedKernel.ActorKind.User && actor.ActorId == id;
            if (!own && !(await access.ForUserAsync(actor.ActorId, null, ct)).Has(Areas.Qualifications, Actions.View)) throw new Wrenchwell.SharedKernel.ForbiddenException();
            return Results.Ok(await svc.ForUserAsync(id, ct));
        }).SignedIn();
        api.MapQualificationEvidence(); // C-03: create and update (JSON or multipart with the evidence file), evidence routes
        api.MapGet("/users/{id:guid}/qualifications/assignment-check", async (Guid id, IQualificationCheck svc, CancellationToken ct) =>
            Results.Ok(await svc.CheckAssignmentAsync(id, null, ct))).Requires(Areas.Qualifications, Actions.View);
        var quals = api.MapGroup("/qualifications");
        quals.MapGet("/{id:guid}", async (Guid id, QualificationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Qualifications, Actions.View);
        quals.MapPost("/{id:guid}/revoke", async (Guid id, ReasonRequest req, QualificationService svc, CancellationToken ct) =>
        {
            await svc.RevokeAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).Requires(Areas.Qualifications, Actions.Edit);
        quals.MapGet("/{id:guid}/history", async (Guid id, QualificationService svc, CancellationToken ct) => Results.Ok(await svc.HistoryAsync(id, ct)))
            .Requires(Areas.Qualifications, Actions.View);

        // ---------- delegation (signed in: an approver manages their own; delegations.* for everyone's) ----------
        var del = api.MapGroup("/delegations");
        del.MapGet("/", async (string? status, DelegationService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(status, ct))).SignedIn();
        del.MapGet("/options", async (DelegationService svc, CancellationToken ct) => Results.Ok(await svc.OptionsAsync(ct))).SignedIn();
        del.MapGet("/{id:guid}", async (Guid id, DelegationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).SignedIn();
        del.MapPost("/", async (CreateDelegation req, DelegationService svc, CancellationToken ct) => Results.Created((string?)null, new { id = await svc.CreateAsync(req, ct) }))
            .SignedIn();
        del.MapPost("/{id:guid}/revoke", async (Guid id, ReasonRequest req, DelegationService svc, CancellationToken ct) =>
        {
            await svc.RevokeAsync(id, req.Reason, ct);
            return Results.NoContent();
        }).SignedIn();

        // ---------- password reset by email (public; the same answer whether or not the account exists) ----------
        var reset = api.MapGroup("/auth/password-reset");
        reset.MapPost("/", async (PasswordResetRequestBody req, HttpContext http, PasswordResetService svc, CancellationToken ct) =>
        {
            await svc.RequestAsync(req, http.Connection.RemoteIpAddress, ct);
            return Results.Accepted((string?)null, new { detail = "If an account uses this address, a reset link is on its way. The link works once and expires soon." });
        }).Public();
        // C-16 (D8): token in the POST body
        reset.MapPost("/peek", async (LinkTokenBody req, PasswordResetService svc, CancellationToken ct) =>
            await svc.PeekAsync(req.Token ?? string.Empty, ct) is { } v ? Results.Ok(v) : Results.NotFound(new { detail = "This reset link is not valid, was already used or has expired." })).Public();
        reset.MapPost("/complete", async (PasswordResetTokenBody req, PasswordResetService svc, CancellationToken ct) =>
            await svc.CompleteAsync(req.Token ?? string.Empty, new PasswordResetCompleteBody(req.Password), ct)
                ? Results.Ok(new { reset = true }) : Results.NotFound(new { detail = "This reset link is not valid, was already used or has expired." })).Public();
        // C-16: the path forms stay for one release, marked deprecated
        reset.MapGet("/{token}", async (string token, HttpContext http, PasswordResetService svc, CancellationToken ct) =>
        {
            LinkTokenDeprecation.Mark(http);
            return await svc.PeekAsync(token, ct) is { } v ? Results.Ok(v) : Results.NotFound(new { detail = "This reset link is not valid, was already used or has expired." });
        }).Public().Deprecated("2026-11-01", "2027-05-01"); // PLT-29: C-16 path-token form (Run 2), sunset after one release
        reset.MapPost("/{token}", async (string token, PasswordResetCompleteBody req, HttpContext http, PasswordResetService svc, CancellationToken ct) =>
        {
            LinkTokenDeprecation.Mark(http);
            return await svc.CompleteAsync(token, req, ct) ? Results.Ok(new { reset = true }) : Results.NotFound(new { detail = "This reset link is not valid, was already used or has expired." });
        }).Public().Deprecated("2026-11-01", "2027-05-01"); // PLT-29: C-16 path-token form (Run 2), sunset after one release
    }
}
