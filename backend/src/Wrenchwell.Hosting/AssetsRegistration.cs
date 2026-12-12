using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Assets.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Round R4 registrations: the asset module (assets, transfers, data quality, edit restrictions, timeline). The
/// structure reader is the seam to the Locations and Catalog modules: replace DbAssetStructureReader with an adapter
/// over their contracts at integration. Timeline sources are additive: later modules register more ITimelineSource.
/// </summary>
public static class AssetsRegistration
{
    public static IServiceCollection AddWrenchwellAssets(this IServiceCollection services)
    {
        services.AddScoped<IAssetStructureReader, DbAssetStructureReader>();
        services.AddScoped<AssetAccess>();
        services.AddScoped<RestrictionEvaluator>();
        services.AddScoped<DataQualityRecorder>();
        services.AddScoped<EquipmentTree>();
        services.AddScoped<AssetService>();
        services.AddScoped<PackFlagBulk>(); // Run 13b R3 (HCF-33)
        services.AddScoped<ClassPackRules>(); // Run 13 R1 (FL2, FL3): class rules from pack_config
        services.AddScoped<VehicleAttributeBatch>(); // Run 13 R1 (FLT-13): attribute batch of a pack class
        services.AddScoped<PackClassAssetList>(); // Run 13 R1 (FLT-12): the Fleet vehicle list
        services.AddScoped<AssetDisposalService>(); // Run 13 R1 (FL5): disposal blockers and decisions
        services.AddScoped<IDisposalGuard, OpenHoldDisposalGuard>();
        services.AddScoped<IDisposalGuard, OpenOutOfServiceDisposalGuard>();
        services.AddScoped<AttributeValueService>(); // Run 9 R2 (PEN-17): effective-dated attributes
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IAttributeValues>(sp => sp.GetRequiredService<AttributeValueService>());
        // Run 14 R1 (F1308): the attribute values with their history rows, and the asset create path for another module (the inline refrigerant appliance)
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IAttributeHistoryReader>(sp => sp.GetRequiredService<AttributeValueService>());
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IAssetQuickCreate, Wrenchwell.Modules.Assets.AssetQuickCreate>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IAttributeBatchPort, Wrenchwell.Modules.Assets.AttributeBatchPort>();
        services.AddScoped<AssetExport>(); // Run 7 R3 ONB-R7-6
        services.AddScoped<DocumentPicker>(); // Run 9 R4 (PEN-29): the document pick list of the qualification scope
        services.AddScoped<IWorkOrderDowntime>(sp => sp.GetRequiredService<AssetService>()); // Run 3 R5a F69: downtime from a work order
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService, OutOfServiceService>(); // Run 12 R4 (F528): out of service by a check
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IReturnToServiceGate, ReturnToServiceGate>(); // Run 12 R4 (S38, F529): the return-to-service gate
        services.AddScoped<AssetQueryService>();
        services.AddScoped<TransferService>();
        services.AddScoped<DataQualityService>();
        services.AddScoped<RestrictionService>();
        services.AddScoped<TimelineService>();
        services.AddScoped<ITimelineSource, StatusTimelineSource>();
        services.AddScoped<ITimelineSource, TransferTimelineSource>();
        services.AddScoped<ITimelineSource, TagTimelineSource>();
        services.AddScoped<ITimelineSource, LocationMoveTimelineSource>();
        services.AddScoped<ITimelineSource, AuditTimelineSource>();
        // UX1 quick find (rule 9.2) and recent items (rule 9.7): the search registry entries of the asset module
        services.AddScoped<AssetSearchScope>();
        services.AddScoped<Wrenchwell.SharedKernel.ISearchProvider, AssetSearchProvider>();
        services.AddScoped<Wrenchwell.SharedKernel.ISearchProvider, LabelCodeSearchProvider>();
        services.AddScoped<Wrenchwell.SharedKernel.IRecordOpenCheck, AssetOpenCheck>();
        return services;
    }
}
