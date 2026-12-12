using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 15 R3 (Pack D credentials; spec Pack D R3 section 5): the signing locks (REC-33), the periodic authenticator check (REC-34) and the access
/// review (REC-35). Administrator reads need users.administer; a person's own account routes need only a session. Another organization's id is
/// the unknown-id 404 (RLS).
/// </summary>
public static class PackDR3Endpoints
{
    public static void MapPackDR3(this RouteGroupBuilder api)
    {
        var locks = api.MapGroup("/signing-locks");
        locks.MapGet("/", async (bool? open, SigningLockService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(open, ct) }))
            .Requires(Areas.Users, Actions.Administer);
        locks.MapGet("/{id:guid}", async (Guid id, SigningLockService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Users, Actions.Administer);

        var account = api.MapGroup("/account");
        account.MapGet("/signing-status", async (SigningLockService svc, CancellationToken ct) => Results.Ok(await svc.StatusAsync(ct))).SignedIn();
        account.MapGet("/credential-check", async (CredentialCheckService svc, CancellationToken ct) => Results.Ok(await svc.MineAsync(ct))).SignedIn();
        account.MapPost("/credential-check", async (CompleteCredentialCheck body, CredentialCheckService svc, CancellationToken ct) => Results.Ok(await svc.CompleteAsync(body, ct)))
            .SignedIn();

        var checks = api.MapGroup("/credential-checks");
        checks.MapGet("/", async (string? result, CredentialCheckService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(result, ct) }))
            .Requires(Areas.Users, Actions.Administer);
        checks.MapGet("/{id:guid}", async (Guid id, CredentialCheckService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Users, Actions.Administer);

        var reviews = api.MapGroup("/access-reviews");
        reviews.MapGet("/due", async (AccessReviewService svc, CancellationToken ct) => Results.Ok(await svc.DueAsync(ct))).Requires(Areas.Users, Actions.Administer);
        reviews.MapPost("/", async (AccessReviewService svc, CancellationToken ct) => Results.Ok(await svc.StartAsync(ct)))
            .Requires(Areas.Users, Actions.Administer).RequiresOperationId();
    }
}
