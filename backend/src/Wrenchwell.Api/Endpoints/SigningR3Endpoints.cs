using Microsoft.Net.Http.Headers;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 9 R3 (PEN-19 to PEN-28; Functional Spec Pack enablement R3 section 5 as ruled by K521 to K526 and D38): record signatures by slot,
/// slot assignments, slot rules, step-up settings, procedure authorizations, certifications and clearance rules in the pack_records area (K525,
/// never the retention area records); verify and as-signed under audit.view (D38); identity attestations and sign-only accounts in users; the
/// security contact in configuration. Every route names a permission (no anonymous link, D10); the services decide site scope (the unknown-id
/// 404 outside it). No DELETE route: assignments are withdrawn, settings withdrawn, authorizations ended, accounts expired or deactivated.
/// </summary>
public static class SigningR3Endpoints
{
    private const string PR = Areas.PackRecords;

    public static void MapSigningR3(this RouteGroupBuilder api)
    {
        // ---------------------------------------------------------------- verify and as-signed (PEN-19, K521, D38)
        api.MapPost("/signatures/{id:guid}/verify", async (Guid id, SignatureService svc, CancellationToken ct) => Results.Ok(await svc.VerifyAsync(id, ct)))
            .Requires(Areas.Audit, Actions.View);
        api.MapGet("/signatures/{id:guid}/as-signed", async (Guid id, SignatureService svc, CancellationToken ct) => Results.Ok(await svc.AsSignedAsync(id, ct)))
            .Requires(Areas.Audit, Actions.View);
        api.MapPost("/record-signatures/{id:guid}/verify", async (Guid id, RecordSignatureService svc, CancellationToken ct) => Results.Ok(await svc.VerifyAsync(id, ct)))
            .Requires(Areas.Audit, Actions.View);
        api.MapGet("/record-signatures/{id:guid}/as-signed", async (Guid id, RecordSignatureService svc, CancellationToken ct) => Results.Ok(await svc.AsSignedAsync(id, ct)))
            .Requires(Areas.Audit, Actions.View);

        // ---------------------------------------------------------------- record signatures by slot (PEN-20 to PEN-22, PEN-24 to PEN-27)
        var pr = api.MapGroup("/pack-records");
        pr.MapPost("/{id:guid}/signatures", async (Guid id, SignRecordSlot req, HttpContext http, RecordSignatureService svc, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await svc.SignAsync(id, req, ct));
            }
            catch (CodedException ex) when (ex.Code == SignatureCodes.Throttled && ex.Extensions is { } x && x.TryGetValue("retryAfterSeconds", out var v) && v is long seconds)
            {
                http.Response.Headers[HeaderNames.RetryAfter] = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                throw;
            }
        }).Requires(PR, Actions.Sign).RequiresOperationId(); // Run 14 R5 (F1444): the sign verb at some site stays the route gate, so a read-only
        // account is refused 403 as before (SAF-43 AC2, Run 9 R4-C); a signer of another site reaches the service, whose site check answers the unknown 404
        pr.MapGet("/{id:guid}/signatures", async (Guid id, RecordSignatureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(id, ct) }))
            .Requires(PR, Actions.View);
        pr.MapGet("/{id:guid}/signature-slots", async (Guid id, RecordSignatureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.SlotsAsync(id, ct) }))
            .Requires(PR, Actions.View);
        // Run 9 R3 close-out: the signing policy of a slot under pack_records.sign (no work_orders.sign needed); outside the caller's sites the unknown-id 404
        pr.MapGet("/{id:guid}/signature-policy", async (Guid id, int? slotNo, RecordSignatureService svc, CancellationToken ct) => Results.Ok(await svc.PolicyAsync(id, slotNo, ct)))
            .Requires(PR, Actions.Sign);
        pr.MapGet("/{id:guid}/signatures/pending", async (Guid id, RecordSignatureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.PendingAsync(id, ct) }))
            .Requires(PR, Actions.View);
        pr.MapPost("/{id:guid}/slot-assignments", async (Guid id, AssignSlot req, RecordSignatureService svc, CancellationToken ct) => Results.Ok(await svc.AssignAsync(id, req, ct)))
            .Requires(PR, Actions.Edit);
        pr.MapPost("/{id:guid}/slot-assignments/{assignmentId:guid}/withdraw", async (Guid id, Guid assignmentId, WithdrawAssignment req, RecordSignatureService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, assignmentId, req, ct))).Requires(PR, Actions.Edit);

        // ---------------------------------------------------------------- slot rules and step-up settings (PEN-20, PEN-21, K523)
        var signing = api.MapGroup("/signing");
        signing.MapGet("/slot-rules", async (string? recordType, RecordSignatureService svc, CancellationToken ct) => Results.Ok(new { items = await svc.SlotRulesAsync(recordType, ct) }))
            .Requires(PR, Actions.View);
        signing.MapGet("/step-up-settings", async (StepUpSettingService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(PR, Actions.View);
        signing.MapPost("/step-up-settings", async (DraftStepUpSetting req, StepUpSettingService svc, CancellationToken ct) => Results.Ok(await svc.DraftAsync(req, ct)))
            .Requires(PR, Actions.Administer).OnAllSites();
        signing.MapPost("/step-up-settings/{id:guid}/approve", async (Guid id, StepUpSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(PR, Actions.Administer).OnAllSites();
        signing.MapPost("/step-up-settings/{id:guid}/withdraw", async (Guid id, WithdrawStepUpSetting req, StepUpSettingService svc, CancellationToken ct) =>
            Results.Ok(await svc.WithdrawAsync(id, req, ct))).Requires(PR, Actions.Administer).OnAllSites();

        // ---------------------------------------------------------------- procedure authorizations (PEN-26)
        api.MapPost("/procedure-authorizations", async (RecordProcedureAuthorization req, ProcedureAuthorizationService svc, CancellationToken ct) =>
            Results.Ok(await svc.RecordAsync(req, ct))).Requires(PR, Actions.Administer).OnAllSites();
        api.MapPost("/procedure-authorizations/{id:guid}/end", async (Guid id, EndProcedureAuthorization req, ProcedureAuthorizationService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndAsync(id, req, ct))).Requires(PR, Actions.Administer).OnAllSites();
        api.MapGet("/procedure-authorizations", async (string? procedureRef, ProcedureAuthorizationService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(procedureRef, ct) })).Requires(PR, Actions.View);

        // ---------------------------------------------------------------- certifications and clearance rules (PEN-28)
        api.MapPost("/certifications", async (CreateCertification req, CertificationService svc, CancellationToken ct) =>
        {
            var c = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/certifications/{c.Id}", c);
        }).Requires(PR, Actions.Sign).RequiresOperationId().ReplayCreatedAsOk();
        api.MapGet("/certifications", async (CertificationService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) }))
            .Requires(PR, Actions.View);
        api.MapGet("/certifications/for-subject", async (string? subjectType, Guid? subjectId, CertificationService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ForSubjectAsync(subjectType, subjectId, ct) })).Requires(PR, Actions.View);
        api.MapGet("/certifications/{id:guid}", async (Guid id, CertificationService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(PR, Actions.View);
        api.MapGet("/status-clearance-rules", async (CertificationService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ClearanceRulesAsync(ct) }))
            .Requires(PR, Actions.View);

        // ---------------------------------------------------------------- identity attestations and the security contact (PEN-23)
        api.MapPost("/users/{id:guid}/identity-attestations", async (Guid id, RecordAttestation req, IdentityAttestationService svc, CancellationToken ct) =>
        {
            var a = await svc.RecordAsync(id, req, ct);
            return Results.Created($"/api/v1/users/{id}/identity-attestations/{a.Id}", a);
        }).Requires(Areas.Users, Actions.Administer).ReplayCreatedAsOk();
        api.MapPost("/users/{id:guid}/identity-attestations/{attestationId:guid}/revoke", async (Guid id, Guid attestationId, RevokeAttestation req, IdentityAttestationService svc,
            CancellationToken ct) => Results.Ok(await svc.RevokeAsync(id, attestationId, req, ct))).Requires(Areas.Users, Actions.Administer);
        api.MapGet("/users/{id:guid}/identity-attestations", async (Guid id, IdentityAttestationService svc, CancellationToken ct) =>
            Results.Ok(new { items = await svc.ListAsync(id, ct) })).Requires(Areas.Users, Actions.View);
        api.MapGet("/settings/security-contact", async (SecurityContactService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct)))
            .Requires(Areas.Configuration, Actions.View);
        api.MapPut("/settings/security-contact", async (SetSecurityContact req, SecurityContactService svc, CancellationToken ct) => Results.Ok(await svc.SetAsync(req, ct)))
            .Requires(Areas.Configuration, Actions.Administer);

        // ---------------------------------------------------------------- sign-only accounts (PEN-25, K526, D10)
        var so = api.MapGroup("/sign-only-accounts");
        so.MapPost("/", async (CreateSignOnlyAccount req, SignOnlyAccountService svc, CancellationToken ct) =>
        {
            var a = await svc.CreateAsync(req, ct);
            return Results.Created($"/api/v1/sign-only-accounts/{a.Id}", a);
        }).Requires(Areas.Users, Actions.Administer).ReturnsSecret();
        so.MapGet("/", async (SignOnlyAccountService svc, CancellationToken ct) => Results.Ok(new { items = await svc.ListAsync(ct) })).Requires(Areas.Users, Actions.View);
        so.MapGet("/{id:guid}", async (Guid id, SignOnlyAccountService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Users, Actions.View);
        so.MapPost("/{id:guid}/extend", async (Guid id, ExtendSignOnlyAccount req, SignOnlyAccountService svc, CancellationToken ct) => Results.Ok(await svc.ExtendAsync(id, req, ct)))
            .Requires(Areas.Users, Actions.Administer);
        so.MapPost("/{id:guid}/deactivate", async (Guid id, DeactivateSignOnlyAccount req, SignOnlyAccountService svc, CancellationToken ct) =>
            Results.Ok(await svc.DeactivateAsync(id, req, ct))).Requires(Areas.Users, Actions.Administer);
    }
}
