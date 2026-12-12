using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Assets;
using Wrenchwell.Modules.Config;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Notifications;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Rules;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 12 R1b (SAF-12 to SAF-15; spec R1 section 4; F523): the one production pack loader and its key handlers, each implemented in the
/// module that owns the target, run in their fixed order; the notice routes and the qualification requirement switch-on observer. The Tools
/// commands load-packs and import-pack, the Worker, the API and the tests all resolve this same IPackContentLoader.
/// </summary>
public static class PackContentRegistration
{
    public static IServiceCollection AddWrenchwellPackContent(this IServiceCollection services)
    {
        services.AddSingleton<IPackContentHandler, NoticesPackHandler>(); // Config (10)
        // Run 14 R2 (F1381; RR7, F1328): the calculation_parameter_sets and calculation_test_vectors handlers check against the registry, so the
        // standalone loader (Tools load-packs, the installed edition) handles both keys as the host does
        services.AddWrenchwellCalculationRegistry();
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Calculations.CalculationParameterSetsPackHandler>();
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Calculations.CalculationTestVectorsPackHandler>();
        services.AddSingleton<IPackContentHandler, FlagDefinitionsPackHandler>(); // Assets (20)
        services.AddSingleton<IPackContentHandler, FlagExclusiveGroupsPackHandler>(); // Run 14 R6 (REF-62): content data only (validated by the manifest validator)
        services.AddSingleton<IPackContentHandler, DocumentKindsPackHandler>(); // Assets (30)
        services.AddSingleton<IPackContentHandler, RecordTypesPackHandler>(); // Retention (40)
        services.AddSingleton<IPackContentHandler, RecordLayoutsPackHandler>(); // Retention (50)
        services.AddSingleton<IPackContentHandler, QualificationRequirementsPackHandler>(); // Identity (60)
        services.AddSingleton<IPackContentHandler, NotificationTypesPackHandler>(); // Notifications (70)
        services.AddSingleton<IPackContentHandler, RoleTemplatesPackHandler>(); // Access (80)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.PermitTemplatesPackHandler>(); // Work (90), Run 12 R2 (SAF-01)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.ClockTemplatesPackHandler>(); // Work (92), Run 12 R3 (SAF-25)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.ReviewTaskTemplatesPackHandler>(); // Work (94), Run 12 R3 (SAF-25, SAF-26, SAF-31)
        services.AddSingleton<IPackContentHandler, AssetClassesPackHandler>(); // Assets (22), Run 12 R4 (S19)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.ChecklistTemplatesPackHandler>(); // Work (96), Run 12 R4 (S19)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Scheduling.PmDefinitionsPackHandler>(); // Scheduling (98), Run 12 R4 (S19)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Reporting.DashboardTilesPackHandler>(); // Reporting (100), Run 12 R2 (F508)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Reporting.ReportDefinitionsPackHandler>(); // Reporting (110), Run 12 R2 (F508)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Reporting.ImportTemplatesPackHandler>(); // Run 14 R7 (REF-69): import template help (content-held)
        services.AddSingleton<IPackContentHandler, ConfigListsPackHandler>(); // Config (15), Run 12 R6 (S33, F908): the lists of list fields
        services.AddSingleton<IPackContentHandler, VisibilityRulesPackHandler>(); // Access (85), Run 12 R6 (F907, F538): role labels checked at load
        services.AddSingleton<IPackContentHandler, PackSettingsPackHandler>(); // Config (16), Run 13 R2 (F1217): content-held protected settings
        services.AddSingleton<IPackContentHandler, SigningStatementsPackHandler>(); // Config (58), Run 15 R1 (REC-09): content-held signing statements
        services.AddSingleton<IPackContentHandler, SignatureLevelSuggestionsPackHandler>(); // Config (59), Run 15 R1 (REC-03): content-held level advice
        services.AddSingleton<IPackContentHandler, SiteFilePackHandler>(); // Config (53), Run 13b R4 (HCF-40): the site file sections (content-held)
        services.AddSingleton<IPackContentHandler, RequestIntakeTargetsPackHandler>(); // Config (52), Run 13 R2 (FL11): content-held request intake targets
        services.AddSingleton<IPackContentHandler, RetentionPoliciesPackHandler>(); // Retention (45), Run 13 R3 (FL6, FLT-21): policy slots on registered types
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.CustomFieldsPackHandler>(); // Work (97), Run 13 R3 (FL7, FLT-19): the work order fields a pack provisions
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.WorkOrderTypesPackHandler>(); // Work (55), Run 14 R4 (REF-41, RR15): pack work order types
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.RequestCategoriesPackHandler>(); // Work (57), Run 13b R3 (HCF-46): pack request categories
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Work.WorkOrderTemplatesPackHandler>(); // Work (56), Run 14 R4 (REF-41, RR15): pack work order templates (before qualification_requirements)
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Inventory.PartChecksPackHandler>(); // Inventory (115), Run 15 R5 (FDA-10): content-held part checks
        services.AddSingleton<IPackContentHandler, Wrenchwell.Modules.Inventory.CalibrationProfilePackHandler>(); // Inventory (95), Run 15 R6 (FDA-24..28): content-held calibration profile
        services.AddSingleton<IPackContentLoader, PackContentLoader>();
        services.AddScoped<PackNoticeService>();
        // Run 12 R4 (S19): the classes and checklist templates first (the qualification requirements of a class and the PMs name them)
        services.AddScoped<IPackSwitchObserver, PackAssetClassProvisioner>();
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PackChecklistTemplateProvisioner>();
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PackWorkOrderTemplateProvisioner>(); // Run 14 R4 (REF-41, RR15): pack work order types and templates after the checklists, before the custom field type requirements
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PackRequestCategoryProvisioner>(); // Run 13b R3 (HCF-46): pack request categories at switch-on and adopt
        services.AddScoped<IPackSwitchObserver, PackQualificationRequirementProvisioner>();
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PermitTemplatePackProvisioner>(); // Run 12 R2 (SAF-01 AC1): the pack permit templates at switch-on
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PackClockReviewTemplateProvisioner>(); // Run 12 R3 (SAF-25): clock and review templates at switch-on
        services.AddScoped<IPackSwitchObserver, PackConfigListProvisioner>(); // Run 12 R6 (F908): the organization's lists of list fields at switch-on
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Inventory.PackPartCheckProvisioner>(); // Run 15 R5 (FDA-10): the pack part checks at switch-on and adopt (after the flags exist)
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Retention.PackReportingRegistrar>(); // Run 12 R6 (SAF-70 AC6, K-RPT9): tiles and report definitions registered once per org and content version
        services.AddScoped<IPackSwitchObserver, PackVisibilityRuleProvisioner>(); // Run 12 R6 (F907, F538): the organization's visibility rules at switch-on
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Work.PackCustomFieldProvisioner>(); // Run 13 R3 (FL7, FLT-19): the custom fields and their per-type mapping
        services.AddScoped<IPackSwitchObserver, Wrenchwell.Modules.Scheduling.PackPmDefinitionProvisioner>(); // Run 12 R4 (S19): the pack PMs at switch-on, last
        return services;
    }

    /// <summary>
    /// The loader for the install and upgrade commands (migrate, load-packs, import-pack), which run before the application's key ring and file
    /// store exist: the same loader and handlers over the database settings only (owner connection), the system clock and console logging.
    /// </summary>
    public static ServiceProvider PackLoaderServices(DatabaseOptions db)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(db);
        services.AddSingleton<SharedKernel.IClock, SharedKernel.SystemClock>();
        services.AddWrenchwellPackContent();
        return services.BuildServiceProvider();
    }
}
