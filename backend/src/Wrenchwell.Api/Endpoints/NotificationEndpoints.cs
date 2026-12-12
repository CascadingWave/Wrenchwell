using Microsoft.EntityFrameworkCore;
using Wrenchwell.Api.Infrastructure;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Api.Endpoints;

/// <summary>
/// Round R3 notifications and platform operations: inbox and preferences (own data, any signed-in user), delivery log,
/// templates and escalation rules (PLT-27), mail settings with test send (PLT-28), background jobs and limits (PLT-06,
/// PLT-49), About and the diagnostic bundle (PLT-05, PLT-42).
/// </summary>
public static class NotificationEndpoints
{
    public static void MapNotifications(this RouteGroupBuilder api)
    {
        var n = api.MapGroup("/notifications");
        n.MapGet("/", async (bool? unread, string? type, int? page, int? pageSize, string? sort, string? dir, InboxService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(unread ?? false, type, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), ct))).SignedIn();
        n.MapGet("/unread-count", async (InboxService svc, CancellationToken ct) => Results.Ok(new { unread = await svc.UnreadCountAsync(ct) })).SignedIn();
        n.MapGet("/types", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Set<NotificationType>().OrderBy(t => t.Name).Select(t => new { code = t.Code, name = t.Name, emergency = t.Emergency, defaultChannels = t.DefaultChannels }).ToListAsync(ct)))
            .SignedIn();
        n.MapGet("/{id:guid}", async (Guid id, InboxService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).SignedIn();
        n.MapPost("/{id:guid}/read", async (Guid id, InboxService svc, CancellationToken ct) => Results.Ok(await svc.MarkReadAsync(id, ct))).SignedIn();
        n.MapPost("/read-all", async (InboxService svc, CancellationToken ct) =>
        {
            var ids = await svc.MarkAllReadWithIdsAsync(ct);
            return Results.Ok(new { marked = ids.Count, ids });
        }).SignedIn();
        n.MapPost("/unread", async (UnreadRequest req, InboxService svc, CancellationToken ct) => Results.Ok(new { restored = await svc.MarkUnreadAsync(req.Ids ?? [], ct) })).SignedIn(); // UX1: Undo of Mark all read
        n.MapPost("/{id:guid}/acknowledge", async (Guid id, InboxService svc, CancellationToken ct) => Results.Ok(await svc.AcknowledgeAsync(id, ct))).SignedIn();
        n.MapGet("/preferences", async (PreferenceService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).SignedIn();
        n.MapPut("/preferences", async (SavePreferencesRequest req, PreferenceService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(req, ct))).SignedIn();

        n.MapGet("/delivery", async (string? status, string? channel, string? type, DateOnly? from, DateOnly? to, int? page, int? pageSize, string? sort, string? dir,
            DeliveryLogService svc, CancellationToken ct) =>
            Results.Ok(await svc.ListAsync(status, channel, type, from, to, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), ct))).Requires(Areas.Notifications, Actions.View);
        n.MapGet("/delivery/{id:guid}", async (Guid id, DeliveryLogService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Notifications, Actions.View);
        n.MapPost("/delivery/messages/{id:guid}/retry", async (Guid id, DeliveryLogService svc, CancellationToken ct) => Results.Ok(await svc.RetryDeadAsync(id, ct)))
            .Requires(Areas.Notifications, Actions.Administer);

        n.MapGet("/templates", async (TemplateService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Notifications, Actions.View);
        n.MapPut("/templates/{type}", async (string type, SaveTemplateRequest req, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(type, req, ct)))
            .Requires(Areas.Notifications, Actions.Administer);
        n.MapPost("/templates/{type}/preview", async (string type, SaveTemplateRequest req, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.PreviewAsync(type, req, ct)))
            .Requires(Areas.Notifications, Actions.Administer);
        n.MapPost("/templates/{type}/revert", async (string type, TemplateService svc, CancellationToken ct) => Results.Ok(await svc.RevertAsync(type, ct)))
            .Requires(Areas.Notifications, Actions.Administer);

        n.MapGet("/escalation-rules", async (EscalationService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Notifications, Actions.View);
        n.MapPost("/escalation-rules", async (SaveEscalationRuleRequest req, EscalationService svc, CancellationToken ct) => Results.Ok(new { id = await svc.AddAsync(req, ct) }))
            .Requires(Areas.Notifications, Actions.Administer);
        n.MapPost("/escalation-rules/{id:guid}/deactivate", async (Guid id, EscalationService svc, CancellationToken ct) =>
        {
            await svc.DeactivateAsync(id, ct);
            return Results.NoContent();
        }).Requires(Areas.Notifications, Actions.Administer);

        var mail = api.MapGroup("/settings/mail");
        mail.MapGet("/", async (MailSettingsService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).Requires(Areas.Organization, Actions.View);
        mail.MapPut("/", async (SaveMailSettingsRequest req, MailSettingsService svc, CancellationToken ct) => Results.Ok(await svc.SaveAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);
        mail.MapPost("/test", async (TestSendRequest req, MailSettingsService svc, CancellationToken ct) => Results.Ok(await svc.TestSendAsync(req, ct))).Requires(Areas.Organization, Actions.Edit);

        var jobs = api.MapGroup("/jobs");
        jobs.MapGet("/", async (string? status, string? kind, string? search, int? page, int? pageSize, string? sort, string? dir, JobMonitor svc, CancellationToken ct) =>
            Results.Ok(JobsAnswer.Of(await svc.ListAsync(status, kind, search, page ?? 1, pageSize ?? 25, new SortRequest(sort, dir), ct)))).Requires(Areas.Organization, Actions.View);
        jobs.MapGet("/{id:guid}", async (Guid id, JobMonitor svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(id, ct))).Requires(Areas.Organization, Actions.View);
        jobs.MapPost("/{id:guid}/retry", async (Guid id, JobMonitor svc, CancellationToken ct) => Results.Ok(await svc.RetryAsync(id, ct))).Requires(Areas.Organization, Actions.Administer);
        jobs.MapPost("/{id:guid}/cancel", async (Guid id, IdentityEndpoints.ReasonBody? body, JobMonitor svc, CancellationToken ct) => Results.Ok(await svc.CancelAsync(id, body?.Reason, ct)))
            .Requires(Areas.Organization, Actions.Administer);
        api.MapGet("/limits", async (ITenantLimits svc, CancellationToken ct) => Results.Ok(await svc.StatusAsync(ct))).Requires(Areas.Organization, Actions.View);

        api.MapGet("/about", async (AboutService svc, CancellationToken ct) => Results.Ok(await svc.GetAsync(ct))).SignedIn();
        api.MapGet("/about/notices", () => Results.Text(AboutService.Notices(), "text/plain; charset=utf-8")).SignedIn();

        var diag = api.MapGroup("/diagnostics/bundles");
        diag.MapGet("/", async (DiagnosticBundleService svc, CancellationToken ct) => Results.Ok(await svc.ListAsync(ct))).Requires(Areas.Organization, Actions.Export);
        diag.MapPost("/", async (DiagnosticBundleService svc, CancellationToken ct) => Results.Ok(await svc.CreateAsync(ct))).Requires(Areas.Organization, Actions.Export);
        diag.MapGet("/{id:guid}/download", async (Guid id, HttpContext http, DiagnosticBundleService svc, CancellationToken ct) =>
        {
            var (name, content) = await svc.DownloadAsync(id, ct);
            return Results.File(content, "application/zip", await SandboxWatermark.FileNameAsync(http, name)); // CO-R7-10 (CSE-R6-18)
        }).Requires(Areas.Organization, Actions.Export);
    }
}

/// <summary>UX1: the ids Mark all read returned, to restore (Undo).</summary>
public sealed record UnreadRequest(Guid[]? Ids);

/// <summary>
/// Run 7 fix round 3 FR-R7-5: the Background jobs list answer plus the runtime status (version, minimum, ok or warn) for the people who can
/// read the jobs page (organization.view); the public /healthz does not carry it.
/// </summary>
public sealed record JobsAnswer(IReadOnlyList<Modules.Operations.Contracts.JobRow> Items, int Total, int PageNumber, int PageSize, JobsRuntime Runtime)
{
    public static JobsAnswer Of(Modules.Operations.Contracts.JobPage page)
    {
        var r = Wrenchwell.Hosting.RuntimeCheck.Current();
        return new JobsAnswer(page.Items, page.Total, page.PageNumber, page.PageSize, new JobsRuntime(r.Version, r.Minimum, r.Status));
    }
}

/// <summary>The running .NET runtime, the minimum and "ok" or "warn".</summary>
public sealed record JobsRuntime(string Version, string Minimum, string Status);
