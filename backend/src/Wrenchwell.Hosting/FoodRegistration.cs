using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Food;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 15 R5 (Pack D Food F2, FDA-05 to FDA-11; spec Pack D R5 1, 4.2, 4.7, 4.8): the Food module implements generic seams only: the asset flag
/// observer (the food-contact value set on an asset with open work), the broken-part record service and the three pack_food_* report sources
/// (F1612). No core module names the pack (W6).
/// </summary>
public static class FoodRegistration
{
    public static IServiceCollection AddWrenchwellFood(this IServiceCollection services)
    {
        services.AddScoped<IAssetFlagObserver, FoodFlagObserver>(); // FDA-06-AC3: the notice to the food safety audience
        services.AddScoped<FoodBrokenPartService>(); // FDA-11: POST/GET /api/v1/food/broken-parts
        services.AddScoped<IPackRowSource, FoodUnclassifiedRows>(); // FDA-05: pack_food_unclassified
        services.AddScoped<IPackRowSource, FoodPartWarningRows>(); // FDA-09, FDA-10: pack_food_part_warnings
        services.AddScoped<IPackRowSource, FoodPartApprovalRows>(); // FDA-08: pack_food_part_approvals
        // Run 15 R6 (FDA-14, FDA-21, FDA-24; F1612): the release skips, the facility repairs and the instruments with no calibration schedule
        services.AddScoped<IPackRowSource, FoodReleaseSkipRows>();
        services.AddScoped<IPackRowSource, FoodFacilityRepairRows>();
        services.AddScoped<IPackRowSource, FoodInstrumentNoScheduleRows>();
        // Run 15 R7 (FDA-33, FDA-35, FDA-36, FDA-39 to FDA-42; spec Pack D R7 4): the observers of core's failure and instrument seams, the record
        // hook of the three R7 types, the draft-from, reclassify and review record services and the review completion of a signed review record
        services.AddScoped<FoodRouteScope>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IWorkOrderFailureObserver, FoodFailureObserver>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IStepInstrumentObserver, FoodInstrumentObserver>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackRecordTypeHook, FoodRecordHook>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPackRecordLifecycle, FoodReviewCompletion>();
        services.AddScoped<PackRecordDraftFromService>();
        services.AddScoped<PackRecordReclassifyService>();
        services.AddScoped<FoodReviewService>();
        // Run 15 R8 (FDA-48, FDA-52 to FDA-56; spec Pack D R8): the calibration guard and CSV identity seams, the outside-records import, the three
        // report sources (F1612), the floor list and the instrument packet and site-file contributors
        services.AddScoped<Wrenchwell.Modules.Inventory.Contracts.ICalibrationWriteGuard, FoodCalibrationGuard>();
        services.AddScoped<Wrenchwell.Modules.Inventory.Contracts.ICalibrationExportIdentity, FoodCalibrationIdentity>();
        services.AddScoped<Wrenchwell.Modules.Imports.Contracts.IImportTemplate, FoodOutsideRecordsImport>();
        services.AddScoped<IPackRowSource, FoodSanitationVsDueRows>();
        services.AddScoped<IPackRowSource, FoodCorrectiveActionRows>();
        services.AddScoped<IPackRowSource, FoodReviewTaskRows>();
        services.AddScoped<FoodFloorService>();
        services.AddScoped<IInstrumentPacketSections, FoodInstrumentPacket>();
        services.AddScoped<ISiteFilePacketSections, FoodSiteFileSections>();
        return services;
    }
}
