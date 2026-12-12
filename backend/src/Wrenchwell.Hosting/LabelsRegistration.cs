using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Labels;
using Wrenchwell.Modules.Labels.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R5b registrations: labels and scanning (AST-24, AST-04 S5/S6, PLT-38 on labels) and the operator and driver
/// badge (PLT-53, owned by the identity module). The QR label base address is the installation's own
/// (Labels:PublicBaseUrl, else Notifications:PublicBaseUrl); nothing here calls out.
/// </summary>
public static class LabelsRegistration
{
    public static IServiceCollection AddWrenchwellLabels(this IServiceCollection services, IConfiguration cfg)
    {
        // code review round 2 (5): a blank Labels value never hides a valid Notifications value (the service checks it is absolute http(s))
        services.Configure<LabelOptions>(o => o.PublicBaseUrl = !string.IsNullOrWhiteSpace(cfg["Labels:PublicBaseUrl"]) ? cfg["Labels:PublicBaseUrl"] : cfg["Notifications:PublicBaseUrl"]);
        services.AddSingleton<ICodeRenderer, CodeRenderer>();
        services.AddScoped<LabelService>();
        services.AddScoped<LocationLabelService>(); // Run 7 R3 ONB-R7-3: location labels (no print record table, RB-10)
        services.AddScoped<LabelsBaseline>();
        services.AddScoped<ITenantBaselineStep>(sp => sp.GetRequiredService<LabelsBaseline>());
        services.AddScoped<ITimelineSource, LabelTimelineSource>();
        services.AddSingleton<BadgeAttemptLimiter>();
        services.AddScoped<BadgeService>();
        return services;
    }
}
