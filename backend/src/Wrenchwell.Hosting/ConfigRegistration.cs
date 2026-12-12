using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.SharedKernel;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>Round R3 registrations: configuration, organization settings, sites and calendars, OpenID Connect sign-in.</summary>
public static class ConfigRegistration
{
    public static IServiceCollection AddWrenchwellConfig(this IServiceCollection services)
    {
        services.AddScoped<IConfigChangeLog, ConfigChangeLog>();
        services.AddScoped<ConfigChangeQueryService>();
        services.AddScoped<IApprovalPolicy, ApprovalPolicy>();
        services.AddScoped<ConfigBaseline>();
        services.AddScoped<IConfigBaseline>(sp => sp.GetRequiredService<ConfigBaseline>());
        services.AddScoped<SettingsService>();
        services.AddScoped<IPrintBranding>(sp => sp.GetRequiredService<SettingsService>()); // R5 labels: printed-output branding (PLT-38)
        services.AddScoped<ConfigListService>();
        services.AddScoped<CustomFieldService>();
        services.AddScoped<NumberingService>();
        services.AddScoped<INumberingService>(sp => sp.GetRequiredService<NumberingService>());
        services.AddScoped<PackSwitchService>();
        services.AddScoped<PackContentAdoptService>(); // Run 14 R1 (REF-02, RR4): adopt a newer content version
        services.AddScoped<DeclaredReports>();
        services.AddScoped<IDeclaredReports>(sp => sp.GetRequiredService<DeclaredReports>()); // Run 12 R3 (RPT-06-AC6): the report codes declared by the packs on
        services.AddScoped<IPackContentInForce>(sp => sp.GetRequiredService<DeclaredReports>()); // Run 12 R6 (SAF-70, D12): the content in force of the packs on
        services.AddScoped<IPackSwitches>(sp => sp.GetRequiredService<PackSwitchService>());
        services.AddScoped<RegulatedRecordsPack>(); // Run 15 R1 (F1606): the one regulated_records gate
        services.AddScoped<RegulatedRecordsSettingsService>(); // Run 15 R1 (REC-01): GET /regulated-records/settings

        services.AddScoped<SiteService>();
        services.AddScoped<ISiteService>(sp => sp.GetRequiredService<SiteService>()); // replaces the R1 registration: one instance per scope
        services.AddScoped<SiteCalendarService>();
        services.AddScoped<ISiteCalendar>(sp => sp.GetRequiredService<SiteCalendarService>());
        services.AddScoped<SiteBusinessClock>();
        services.AddScoped<IBusinessClock>(sp => sp.GetRequiredService<SiteBusinessClock>()); // Run 3 R1b WOM-06: business minutes of the response clock
        services.AddScoped<ISiteCalendarReader>(sp => sp.GetRequiredService<SiteBusinessClock>()); // Run 4 R1a: calendar for SiteDateMath / ComputeDue
        services.AddScoped<ISiteSchedule, SiteScheduleService>(); // Run 4 R1b: site time zone history and calendar exclusions (PLN-09, PLN-08)

        // PLT-14: OpenID Connect behind IExternalLoginProvider (SAML 2.0 would be a second implementation, deferred).
        // The named client is used only for an organization's configured and enabled provider (PLT-04).
        // R6f finding 11 (D84): every call passes the private-network guard (hosted organizations: no SSRF to internal addresses);
        // R6g item 1 (D87): redirects are never followed and the connection itself is checked at connect time
        services.AddHttpClient(OidcExternalLoginProvider.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => PrivateNetworkPolicy.CreatePrimaryHandler())
            .AddHttpMessageHandler(() => new PrivateNetworkGuardHandler());
        services.AddScoped<IExternalLoginProvider, OidcExternalLoginProvider>();
        services.AddScoped<IdentityProviderService>();
        services.AddScoped<ExternalSignInService>();
        services.AddScoped<SamlSignInService>(); // C-01
        services.AddScoped<SamlReplayPurgeJobs>(); // C-01 replay table purge
        return services;
    }
}

/// <summary>
/// C-01 (Identity addendum 2.4; M027): every Worker cycle, per organization, removes app.saml_assertion_seen rows whose
/// expires_at has passed on the injected clock (a technical replay table, purge by design; no audit, no retention class).
/// A failure is logged with the organization id and does not stop the cycle.
/// </summary>
public sealed class SamlReplayPurgeJobs(IUnitOfWork uow, IClock clock, Microsoft.Extensions.Logging.ILogger<SamlReplayPurgeJobs> log)
{
    public static async Task RunInScopeAsync(IServiceScopeFactory scopes, Guid org, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SamlReplayPurgeJobs>().RunForOrganizationAsync(org, ct);
    }

    public async Task<int> RunForOrganizationAsync(Guid org, CancellationToken ct)
    {
        try
        {
            return await uow.RunAsync(org, async sp =>
            {
                var now = clock.UtcNow;
                return await sp.GetRequiredService<Wrenchwell.Data.AppDbContext>().Set<Wrenchwell.Data.Entities.SamlAssertionSeen>()
                    .Where(x => x.ExpiresAt < now).ExecuteDeleteAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("SAML replay purge failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // Run 17 R4 (S17-19)
            return 0;
        }
    }
}
