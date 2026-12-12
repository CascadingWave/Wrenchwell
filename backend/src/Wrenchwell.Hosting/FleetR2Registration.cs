using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 13 R2 (Pack B Fleet, DVIR): the protected pack settings, the PIN signature and the badge PIN check, the check holds and the defect work
/// orders (core, additive), the audience notices, the generic request intake and the DVIR driver service (the one intake handler and the one
/// caller of the internal pack record create).
/// </summary>
public static class FleetR2Registration
{
    public static IServiceCollection AddWrenchwellFleetR2(this IServiceCollection services)
    {
        services.AddScoped<PackSiteSettingService>();
        services.AddScoped<IBadgePinCheck, BadgePinCheck>();
        services.AddScoped<PackPinSigning>();
        services.AddScoped<ICheckHolds>(sp => sp.GetRequiredService<HoldService>());
        services.AddScoped<IDefectWorkOrders>(sp => sp.GetRequiredService<WorkOrderService>());
        services.AddScoped<IAudienceNotifier, AudienceNotifier>();
        services.AddScoped<FleetDriverService>();
        services.AddScoped<IPackRecordIntakeHandler>(sp => sp.GetRequiredService<FleetDriverService>());
        // Run 13 Gate 4 code review round 2 (CR2-5): the handler's type and route in the lightweight registry the generic create reads (F1293)
        services.AddSingleton(new PackRecordIntakeRoute(FleetDriverService.RecordTypeCode, FleetDriverService.CreateRouteText));
        services.AddScoped<IRequestRecordIntake, RequestRecordIntake>();
        services.AddScoped<RequestRecordConversion>();
        return services;
    }
}
