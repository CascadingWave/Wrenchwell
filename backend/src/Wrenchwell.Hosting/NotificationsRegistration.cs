using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Operations;
using Wrenchwell.Modules.Operations.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>Round R3 notifications and platform operations (PLT-27, PLT-28, PLT-06, PLT-49, PLT-05, PLT-42, PLT-04).</summary>
public static class NotificationsRegistration
{
    public static IServiceCollection AddWrenchwellNotifications(this IServiceCollection services, IConfiguration cfg)
    {
        // hosts register their configuration already; tools and the test fixture build a bare collection
        services.TryAddSingleton(cfg);
        services.AddSingleton<IMailTransport, MailKitTransport>();
        services.AddScoped<MailSettingsService>();
        services.AddScoped<Notifier>();
        services.AddScoped<INotifier>(sp => sp.GetRequiredService<Notifier>());
        services.AddScoped<IContactMailer, ContactMailer>(); // Run 3 R2a F25: the contact of an anonymous request (no user id)
        services.AddScoped<InboxService>();
        services.AddScoped<PreferenceService>();
        services.AddScoped<DeliveryLogService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<EscalationService>();
        services.AddScoped<OutboxDelivery>();
        services.AddScoped<TenantLimits>();
        services.AddScoped<ITenantLimits>(sp => sp.GetRequiredService<TenantLimits>());
        services.AddScoped<JobMonitor>();
        services.AddScoped<JobAlerts>();
        services.AddScoped<AboutService>();
        services.AddScoped<DiagnosticBundleService>();
        services.AddScoped<NotificationJobs>();
        // Run 8 PLT-27-R8 / MR8-20 (K8-46, K8-53): the push channel. The in-process fake is the ONLY provider (no egress); one
        // instance per container so what it records is visible to the composition that sent it
        services.AddSingleton<FakePushProvider>();
        services.AddSingleton<IPushProvider>(sp => sp.GetRequiredService<FakePushProvider>());
        // W6-F (K8-109 B1): the providers with a real sender in this process - the fake only; the others fail closed
        services.AddSingleton<IPushSenders>(sp => sp.GetRequiredService<FakePushProvider>());
        services.AddScoped<PushDispatchJob>();
        services.AddScoped<PushRegistrationService>();
        services.AddScoped<IPushRegistrationInvalidator>(sp => sp.GetRequiredService<PushRegistrationService>());
        services.AddScoped<PushSettingsService>();
        services.AddScoped<PushRegistrationPurgeJob>(); // R8-47 (D35): invalidated registrations past the window
        return services;
    }
}

/// <summary>
/// The Worker's notification work per organization (one call from <see cref="OrganizationJobs.RunCycleAsync"/>):
/// outbox delivery, escalations and job-failure alerts, each in its own unit of work so one failing step never
/// blocks the others. A delivery run that throws is itself recorded as a failed notification_delivery job.
/// Run 8 R4 (K8-46, R8-47): push dispatch (its own claim-send-record job, after the outbox) and the push registration purge.
/// </summary>
public sealed class NotificationJobs(IUnitOfWork uow, IClock clock, ILogger<NotificationJobs> log, PushRegistrationPurgeJob pushPurge)
{
    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationJobs>().RunAsync(org, ct);
    }

    public async Task RunAsync(Guid org, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, sp => { SystemJob(sp, "notification_delivery"); return sp.GetRequiredService<OutboxDelivery>().RunAsync(ct); }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Notification delivery failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19): mail text can hold addresses
            await RecordFailureAsync(org, ex, ct);
        }

        await StepAsync(org, "push_dispatch", sp => sp.GetRequiredService<PushDispatchJob>().RunAsync(ct), ct);
        await StepAsync(org, "escalation", sp => sp.GetRequiredService<EscalationService>().RunAsync(ct), ct);
        await StepAsync(org, "job_alerts", async sp => (await sp.GetRequiredService<JobAlerts>().RunAsync(ct)).Raised, ct);
        await pushPurge.RunForOrganizationAsync(org, ct);
    }

    private async Task StepAsync(Guid org, string name, Func<IServiceProvider, Task<int>> work, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, sp => { SystemJob(sp, name); return work(sp); }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Notification step {Step} failed for organization {OrgId}: {ErrorType}", name, org, ex.GetType().Name); // Run 17 R4 (S17-19)
        }
    }

    private async Task RecordFailureAsync(Guid org, Exception ex, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var now = clock.UtcNow;
                db.Add(new Data.Entities.BackgroundJobRecord
                {
                    OrgId = org, Id = Ids.New(), JobKind = JobKinds.NotificationDelivery, Status = "failed", QueuedAt = now, StartedAt = now, FinishedAt = now, Attempts = 1,
                    FailureDetail = "The delivery run stopped: " + (ex.Message.Length > 1900 ? ex.Message[..1900] : ex.Message),
                });
                await db.SaveChangesAsync(ct);
                return 0;
            }, ct);
        }
        catch (Exception inner) when (inner is not OperationCanceledException)
        {
            log.LogError("Could not record the failed delivery run for organization {OrgId}: {ErrorType}", org, inner.GetType().Name); // Run 17 R4 (S17-19)
        }
    }

    private static void SystemJob(IServiceProvider sp, string kind)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} ({kind})";
        actor.Source = "job";
    }
}
