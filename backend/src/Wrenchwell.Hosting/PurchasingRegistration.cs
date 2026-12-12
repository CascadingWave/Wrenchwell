using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Inventory.Contracts;
using Wrenchwell.Modules.Purchasing;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 5 R3 registrations of the purchasing module (INV-18, 20, 22, 23, 24; r3_design.md section 3): vendors, requisitions, purchase
/// orders, receiving, the notices and insurance reminders, and the seams Inventory reads: IOnOrderSource, IOpenRequisitionLines and
/// IPreferredVendor (one OnOrderSource; replaces the R1 NoOnOrder and the NoOpenRequisitionLines placeholders) and IRequisitionDrafts.
/// IDirectPurchaseCost is registered by the work module. Nothing here calls out (no-egress): no vendor email, no PDF.
/// </summary>
public static class PurchasingRegistration
{
    public static IServiceCollection AddWrenchwellPurchasing(this IServiceCollection services)
    {
        services.AddScoped<PurchasingAccess>();
        services.AddScoped<IRequisitionPriceVisibility>(sp => sp.GetRequiredService<PurchasingAccess>()); // Run 7 CO-R7-13 (CSE-R6-28)
        services.AddScoped<PurchasingLookups>();
        services.AddScoped<PurchasingRuleValues>();
        services.AddScoped<InsuranceCheck>();
        services.AddScoped<PriceHistory>();
        services.AddScoped<PurchasingNotices>();
        services.AddScoped<VendorService>();
        services.AddScoped<RequisitionService>();
        services.AddScoped<PurchaseOrderService>();
        services.AddScoped<ReceivingService>();
        services.AddScoped<PurchaseOrderInvoiceService>(); // Run 16 R2 (INV-25)
        services.AddScoped<InsuranceReminders>();
        services.AddScoped<OnOrderSource>();
        services.AddScoped<IOnOrderSource>(sp => sp.GetRequiredService<OnOrderSource>());
        services.AddScoped<IOpenRequisitionLines>(sp => sp.GetRequiredService<OnOrderSource>());
        services.AddScoped<IPreferredVendor>(sp => sp.GetRequiredService<OnOrderSource>());
        services.AddScoped<RequisitionDrafts>();
        services.AddScoped<IRequisitionDrafts>(sp => sp.GetRequiredService<RequisitionDrafts>());
        return services;
    }
}
