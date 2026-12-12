using Microsoft.Extensions.DependencyInjection;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 13 R4 (Pack B Fleet: inspector qualification, official out-of-service order, roadside inspection, vehicle file and board; FLT-44 to
/// FLT-52): the vehicle file cover, the record rules of the R4 layout keys, the cover item finders, the open order reader and the board and
/// files-in-retention sources. Every rule is pack data; nothing here names a pack, record type or flag.
/// </summary>
public static class FleetR4Registration
{
    public static IServiceCollection AddWrenchwellFleetR4(this IServiceCollection services)
    {
        services.AddScoped<Wrenchwell.Modules.Reporting.FleetR4VehicleCover>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IOfficialOrderOutOfService, Wrenchwell.Modules.Assets.OfficialOrderOutOfService>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IDisposalGuard, Wrenchwell.Modules.Assets.OpenOfficialOrderDisposalGuard>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IOpenOrderRecords, Wrenchwell.Modules.Retention.OpenOrderRecords>();
        services.AddScoped<Wrenchwell.Modules.Retention.IPackRecordTypeRules, Wrenchwell.Modules.Retention.FleetR4RecordRules>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IReviewEventSubjects, Wrenchwell.Modules.Retention.FleetR4ReviewSubjects>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPacketItemFinder, Wrenchwell.Modules.Retention.LatestPassingItemFinder>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPacketItemFinder, Wrenchwell.Modules.Retention.CountItemFinder>();
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPacketItemFinder, Wrenchwell.Modules.Retention.FlagItemFinder>();
        return services;
    }
}
