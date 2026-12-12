using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory;
using Wrenchwell.Modules.Inventory.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R1 registrations of the inventory module (Addendum D1, D5, D18): the stock ledger behind IStockService, the part catalogue
/// behind IPartCatalog, storerooms and bins, units, the negative-stock setting and the part and bin labels and scan lookup.
/// IOnOrderSource answers zero until Purchasing (R3) registers its own. Nothing here calls out (no-egress).
/// </summary>
public static class InventoryRegistration
{
    public static IServiceCollection AddWrenchwellInventory(this IServiceCollection services)
    {
        services.AddScoped<InventoryAccess>();
        services.AddScoped<StockLedger>();
        services.AddScoped<IStockService>(sp => sp.GetRequiredService<StockLedger>());
        services.AddScoped<StockService>();
        services.AddScoped<PartService>();
        services.AddScoped<IPartCatalog>(sp => sp.GetRequiredService<PartService>());
        services.AddScoped<LocationService>();
        services.AddScoped<UnitService>();
        services.AddScoped<InventorySettingsService>();
        services.AddScoped<CostingReadService>(); // Run 16 R1 (INV-14c)
        services.AddScoped<InventoryLabelService>();
        services.AddScoped<InventoryBaseline>();
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantBaselineStep>(sp => sp.GetRequiredService<InventoryBaseline>());
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantUpgradeStep>(sp => sp.GetRequiredService<InventoryBaseline>());
        // Run 5 R3: IOnOrderSource is registered by Purchasing (the NoOnOrder class stays for tests only)
        // Run 5 R2: reservations, availability and readiness, the parts review queue
        services.AddScoped<ReservationService>();
        services.AddScoped<IStockReservations>(sp => sp.GetRequiredService<ReservationService>());
        services.AddScoped<AvailabilityService>();
        services.AddScoped<IPartsAvailability>(sp => sp.GetRequiredService<AvailabilityService>());
        services.AddScoped<PartReviewService>();
        // Run 5 R3: reorder suggestions and the sweep (IRequisitionDrafts, IOnOrderSource, IOpenRequisitionLines and IPreferredVendor come from Purchasing)
        services.AddScoped<ReorderService>();
        services.AddScoped<IReorderSuggestions>(sp => sp.GetRequiredService<ReorderService>());
        services.AddScoped<InventoryReorderJobs>();
        // Run 5 R4: counts, calibration (and the asset side's calibration status), the plan job, the balance check, the daily sweeps and the reminder sources
        services.AddScoped<InventoryR4Support>();
        services.AddScoped<CountService>();
        services.AddScoped<CalibrationService>();
        services.AddScoped<InstrumentCalibrationStatus>();
        services.AddScoped<IInstrumentCalibration>(sp => sp.GetRequiredService<InstrumentCalibrationStatus>());
        services.AddScoped<IReturnCalibrationRule, PassingCalibrationRule>(); // Run 15 R6 (FDA-28, RC7): the return gate's passing-calibration rule (R7 adds its at-vendor rule)
        services.AddScoped<IReturnCalibrationRule, AtVendorReturnRule>(); // Run 15 R7 (FDA-32): the at-vendor rule (a vendor record with its certificate, approved after the send-out)
        services.AddScoped<InventoryCountPlanner>();
        services.AddScoped<InventoryConsistency>();
        services.AddScoped<InventoryDailySweeps>();
        services.AddScoped<InventoryReminders>();
        services.AddScoped<InventoryCountPlanJob>();
        services.AddScoped<InventoryBalanceCheckJob>();
        services.AddScoped<InventoryDailySweepJobs>();
        return services;
    }
}
