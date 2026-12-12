using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Healthcare;
using Wrenchwell.Modules.Healthcare.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Run 13b R2 (HCF-19 to HCF-26, HCF-28, HCF-29; spec R2 5): the Healthcare impairment routes. Every route resolves its ids under RLS and the
/// healthcare site grant: another organization's id, an id outside the caller's sites and a site where the pack is off answer the same 404 as
/// an unknown id. Every write is person-only (403 regulated_action_person_only, audited) and takes X-Client-Operation-Id (a replay answers the
/// first result). The slot sign-off itself is the generic POST /pack-records/{id}/sign; the remote on-call path checks first, then signs.
/// </summary>
public static class HealthcareEndpoints
{
    public static void MapHealthcare(this RouteGroupBuilder api)
    {
        var h = api.MapGroup("/healthcare");
        h.MapPost("/impairments", async (OpenImpairment body, ImpairmentService svc, CancellationToken ct) =>
        {
            var v = await svc.OpenAsync(body, ct);
            return Results.Created($"/api/v1/healthcare/impairments/{v.Id}", v);
        }).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        h.MapGet("/impairments/board", async (HttpRequest req, ImpairmentRows rows, HealthcareAccess access, CancellationToken ct) =>
            Results.Ok(new { items = await rows.RowsAsync(await access.PackSitesAsync(ct), Filter(req), false, ct) })).Requires(Areas.Healthcare, Actions.View);
        h.MapGet("/impairments/history", async (HttpRequest req, ImpairmentRows rows, HealthcareAccess access, CancellationToken ct) =>
            Results.Ok(new { items = await rows.RowsAsync(await access.PackSitesAsync(ct), Filter(req), true, ct) })).Requires(Areas.Healthcare, Actions.View);
        h.MapGet("/impairments/{id:guid}", async (Guid id, ImpairmentService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct)))
            .Requires(Areas.Healthcare, Actions.View);
        h.MapGet("/impairments/{id:guid}/elapsed", async (Guid id, ImpairmentService svc, CancellationToken ct) => Results.Ok(await svc.ElapsedAsync(id, ct)))
            .Requires(Areas.Healthcare, Actions.View);
        h.MapPost("/impairments/{id:guid}/responses", async (Guid id, RecordImpairmentResponse body, ImpairmentService svc, CancellationToken ct) =>
            Results.Created($"/api/v1/healthcare/impairments/{id}", await svc.RespondAsync(id, body, ct))).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId()
            .ReplayCreatedAsOk(); // a response is a new entry (201); a replay answers 200 with the same body
        h.MapPost("/impairments/{id:guid}/restoration", async (Guid id, RecordImpairmentRestoration body, ImpairmentService svc, CancellationToken ct) =>
            Results.Ok(await svc.RestoreAsync(id, body, ct))).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId();
        h.MapPost("/impairments/{id:guid}/sign-remote", async (Guid id, RemoteImpairmentSign body, ImpairmentService svc, RecordSignatureService signing, CancellationToken ct) =>
        {
            // review fix (FX2-D, F1545 revised): the version the verifier read is required (optimistic concurrency inside the slot signing)
            await svc.PrepareRemoteSignAsync(id, body, ct); // the unknown-id 404, the person and verb checks first
            if (body.RecordVersion is not { } read) throw new Wrenchwell.SharedKernel.ValidationException("recordVersion", "recordVersion required: give the version of the record you read.");
            svc.MarkRemote(body); // D3: the final-sign rules write restoration_signed with mode remote_on_call
            // the slot of the sign-off (slot 1) through the slot signing service: the same ceremony, separation and audit as the in-person path
            return Results.Ok(await signing.SignAsync(id, new SignRecordSlot(1, read, null, body.Password, body.SecondFactorCode, body.Credential, body.SecondFactor), ct));
        }).Requires(Areas.Healthcare, Actions.VerifyRemote).RequiresOperationId();
        h.MapPost("/impairments/{id:guid}/fire-watch", async (Guid id, ImpairmentService svc, CancellationToken ct) => Results.Ok(await svc.StartFireWatchAsync(id, ct)))
            .Requires(Areas.Healthcare, Actions.Create).RequiresOperationId();
        h.MapPost("/impairments/{id:guid}/fire-watch/entries", async (Guid id, FireWatchEntryRequest body, ImpairmentService svc, CancellationToken ct) =>
        {
            var e = await svc.FireWatchEntryAsync(id, body, ct);
            return Results.Created($"/api/v1/healthcare/impairments/{id}", e);
        }).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        h.MapPost("/impairments/{id:guid}/fire-watch/addendum", async (Guid id, FireWatchAddendumRequest body, ImpairmentService svc, CancellationToken ct) =>
        {
            var e = await svc.FireWatchAddendumAsync(id, body, ct);
            return Results.Created($"/api/v1/healthcare/impairments/{id}", e);
        }).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        h.MapPost("/impairments/{id:guid}/fire-watch/end", async (Guid id, FireWatchEndRequest body, ImpairmentService svc, CancellationToken ct) =>
            Results.Ok(await svc.EndFireWatchAsync(id, body, ct))).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId();
        h.MapPost("/impairments/{id:guid}/fire-watch/renew", async (Guid id, ImpairmentService svc, CancellationToken ct) => Results.Ok(await svc.RenewFireWatchAsync(id, ct)))
            .Requires(Areas.Healthcare, Actions.Create).RequiresOperationId();
        h.MapPost("/prompts/accept", async (AcceptImpairmentPrompt body, ImpairmentPrompts svc, CancellationToken ct) =>
        {
            var v = await svc.AcceptAsync(body, ct);
            return Results.Created($"/api/v1/healthcare/impairments/{v.Id}", v);
        }).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        h.MapPost("/prompts/dismiss", async (DismissImpairmentPrompt body, ImpairmentPrompts svc, CancellationToken ct) =>
        {
            var id = await svc.DismissAsync(body, ct);
            return Results.Created($"/api/v1/pack-records/{id}", new { id });
        }).Requires(Areas.Healthcare, Actions.Create).RequiresOperationId().ReplayCreatedAsOk();
        // Run 13b R2 (HCF-20-AC3, HR7): the protected pack settings (draft, then a second administrator approves, never the drafter; PackSiteSettingService)
        h.MapGet("/settings", async (Guid? siteId, Wrenchwell.Modules.Config.PackSiteSettingService svc, HealthcarePackIdentity pack, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(pack.PackCode, Areas.Healthcare, siteId, ct))).Requires(Areas.Healthcare, Actions.View);
        h.MapPut("/settings/{key}", async (string key, Wrenchwell.Modules.Config.Contracts.DraftPackSetting body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                HealthcarePackIdentity pack, CancellationToken ct) => Results.Ok(await svc.DraftAsync(pack.PackCode, key, body, ct)))
            .Requires(Areas.Healthcare, Actions.Administer);
        h.MapPost("/settings/{id:guid}/approve", async (Guid id, Wrenchwell.Modules.Config.PackSiteSettingService svc, CancellationToken ct) => Results.Ok(await svc.ApproveAsync(id, ct)))
            .Requires(Areas.Healthcare, Actions.Administer).RequiresOperationId();
        h.MapPost("/settings/{id:guid}/withdraw", async (Guid id, Wrenchwell.Modules.Config.Contracts.WithdrawPackSetting? body, Wrenchwell.Modules.Config.PackSiteSettingService svc,
                CancellationToken ct) => Results.Ok(await svc.WithdrawAsync(id, body, ct))).Requires(Areas.Healthcare, Actions.Administer).RequiresOperationId();
        h.MapGet("/prompt-dismissals", async (PromptDismissalRows rows, HealthcareAccess access, CancellationToken ct) =>
            Results.Ok(new { items = await rows.RowsAsync(await access.PackSitesAsync(ct), ct) })).Requires(Areas.Healthcare, Actions.View);
    }

    /// <summary>The board filters (siteId, buildingId, systemAssetId, from, to, overLimit, noResponse), names lower-case (PackRowFilter).</summary>
    private static PackRowFilter Filter(HttpRequest req)
    {
        // D5 (HCF-28-AC2): a malformed date or an inverted range is refused 422, never silently ignored
        static DateOnly? Day(HttpRequest r, string key)
        {
            var raw = r.Query[key].ToString();
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return DateOnly.TryParseExact(raw, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
                ? d : throw new Wrenchwell.SharedKernel.ValidationException(key, "Enter the date as yyyy-MM-dd.");
        }

        if (Day(req, "from") is { } f && Day(req, "to") is { } t && f > t) throw new Wrenchwell.SharedKernel.ValidationException("to", "The end of the range is before its start.");
        // final-head review F3: the shared report filter rule (400 filter_too_long, at most 20), never a silent drop
        var p = ApiSurfaceEndpoints.ReportFilters(req, []);
        return new PackRowFilter(null, Day(req, "from"), Day(req, "to"), p);
    }
}
