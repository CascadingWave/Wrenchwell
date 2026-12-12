using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Reporting;
using Wrenchwell.Modules.Reporting.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 6 R1 registrations of the reporting module (Addendum D1, D3, D5; contract sections 1 to 7): the one gate (IReportAccess), the KPI
/// library, settings, targets, snapshots and their nightly job, the two R1 calculators, the platform KPI baseline (provisioning and the release
/// upgrade, O6) and the Scheduling read of the PM KPI definition text (IPmKpiText, C-12). Tenant scope only; nothing here calls out.
/// </summary>
public static class ReportingRegistration
{
    public static IServiceCollection AddWrenchwellReporting(this IServiceCollection services)
    {
        services.AddScoped<ReportAccess>();
        services.AddScoped<IReportAccess>(sp => sp.GetRequiredService<ReportAccess>());
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmKpiText, Wrenchwell.Modules.Scheduling.PmKpiTextReader>();
        services.AddScoped<KpiStore>();
        services.AddScoped<KpiRag>();
        services.AddScoped<KpiLibraryService>();
        services.AddScoped<IKpiLibrary>(sp => sp.GetRequiredService<KpiLibraryService>());
        services.AddScoped<KpiTargetService>();
        services.AddScoped<KpiSnapshotService>();
        services.AddScoped<IKpiCalculator, BacklogOpenCalculator>();
        services.AddScoped<IKpiCalculator, OverdueCountCalculator>();
        // Run 6 R2a (contract 1): one calculator per non-deferred KPI code (RPT-09 to RPT-12, R 12.5); cost.budget_vs_actual reads BudgetService (RPT-27)
        services.AddScoped<IKpiCalculator, AgingCalculator>();
        services.AddScoped<IKpiCalculator, ScheduleComplianceCalculator>();
        services.AddScoped<IKpiCalculator, PmComplianceCalculator>();
        services.AddScoped<IKpiCalculator, PlannedPctCalculator>();
        services.AddScoped<IKpiCalculator, ReactivePctCalculator>();
        services.AddScoped<IKpiCalculator, ProactivePctCalculator>();
        services.AddScoped<IKpiCalculator, ReopenRateCalculator>();
        services.AddScoped<IKpiCalculator, FirstTimeCompletionCalculator>();
        services.AddScoped<IKpiCalculator, RequestApprovalTimeCalculator>();
        services.AddScoped<IKpiCalculator, DeclineReasonsCalculator>();
        services.AddScoped<IKpiCalculator, DowntimeHoursCalculator>();
        services.AddScoped<IKpiCalculator, AvailabilityCalculator>();
        services.AddScoped<IKpiCalculator, MttrCalculator>();
        services.AddScoped<IKpiCalculator, MtbfCalculator>();
        services.AddScoped<IKpiCalculator, FailuresByModeCalculator>();
        services.AddScoped<IKpiCalculator, BadActorsCalculator>();
        services.AddScoped<IKpiCalculator, CostByTypeCalculator>();
        services.AddScoped<IKpiCalculator, CostPerWoCalculator>();
        services.AddScoped<IKpiCalculator, CostPlannedVsReactiveCalculator>();
        services.AddScoped<IKpiCalculator, CostPerAssetCalculator>();
        services.AddScoped<IKpiCalculator, DowntimeCostCalculator>();
        services.AddScoped<IKpiCalculator, CostPctOfRavCalculator>();
        services.AddScoped<IKpiCalculator, StockValueCalculator>();
        services.AddScoped<IKpiCalculator, TurnsCalculator>();
        services.AddScoped<IKpiCalculator, StockoutCountCalculator>();
        services.AddScoped<IKpiCalculator, StockoutRateCalculator>();
        services.AddScoped<IKpiCalculator, FillRateCalculator>();
        services.AddScoped<IKpiCalculator, SlowMoversCalculator>();
        services.AddScoped<IKpiCalculator, ScrapCostCalculator>();
        services.AddScoped<IKpiCalculator, DataQualityOpenCalculator>();
        services.AddScoped<IKpiCalculator, RequiredFieldsCalculator>();
        services.AddScoped<IKpiCalculator, InspectionsOverdueCalculator>();
        services.AddScoped<IKpiCalculator, CalibrationOverdueCalculator>();
        services.AddScoped<IKpiCalculator, CertificatesExpiringCalculator>();
        services.AddScoped<IKpiCalculator, ClockBreachesCalculator>();
        services.AddScoped<IKpiCalculator, BudgetVsActualCalculator>();
        services.AddScoped<ReportingBaseline>();
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantBaselineStep>(sp => sp.GetRequiredService<ReportingBaseline>());
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantUpgradeStep>(sp => sp.GetRequiredService<ReportingBaseline>());
        // Run 12 R3b (F741): release revisions of platform KPI definitions, after the baseline seeds missing codes (registration order is run order)
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantUpgradeStep, KpiDefinitionRevisions>();
        services.AddScoped<KpiSnapshotJob>();
        // Run 6 R2a: budgets (RPT-27), the data-quality dashboard (RPT-18), the report runner and the compliance reports (RPT-15, K299)
        services.AddScoped<BudgetService>();
        services.AddScoped<DataQualityDashboard>();
        services.AddScoped<ReportRunner>();
        services.AddScoped<ComplianceReports>();
        // Run 6 R3a (builder C3): dashboards and their seeded defaults (after ReportingBaseline: the tiles name its KPIs), the operations page,
        // KPI alerts (evaluated by KpiSnapshotJob), the import/export catalog and the kpi_targets and report_budgets import templates
        services.AddScoped<DashboardService>();
        services.AddScoped<DashboardBaseline>();
        services.AddScoped<Wrenchwell.Modules.Tenancy.Contracts.ITenantUpgradeStep>(sp => sp.GetRequiredService<DashboardBaseline>());
        services.AddScoped<OpsLeaderPage>();
        services.AddScoped<PackDashboardPage>(); // Run 12 R6 (SAF-70, D12): a role template's default page (safety_compliance) and its tiles
        services.AddScoped<PackReplacingTiles>(); // Run 12 R6 (SAF-11 AC3): a pack tile replacing a list tile for viewers of its record type
        services.AddScoped<KpiAlertService>();
        services.AddScoped<ImportExportCatalog>();
        services.AddScoped<Wrenchwell.Modules.Imports.Contracts.IImportTemplate, KpiTargetImportTemplate>();
        services.AddScoped<Wrenchwell.Modules.Imports.Contracts.IImportTemplate, ReportBudgetImportTemplate>();
        // Run 6 R3a (builder B3): the allow-listed composer (builder, catalog and saved-report runs and exports), the report catalog and saved reports
        services.AddScoped<ReportBuilder>();
        services.AddScoped<ReportCatalog>();
        services.AddScoped<SavedReportService>();
        // Run 6 R4a (builder C4, PLT-30): webhook subscriptions, the pull feed, the emit job and the disabled push seam (no outbound call, RS6)
        services.AddScoped<WebhookService>();
        services.AddScoped<WebhookFeed>();
        services.AddScoped<WebhookEmitter>();
        services.AddScoped<WebhookEmitJob>();
        services.AddSingleton<IWebhookPushDispatcher, DisabledWebhookPushDispatcher>();
        // Run 6 R4a (builder A4): RPT-24 Part A KPI reads of the versioned API (list, snapshot values, definition)
        services.AddScoped<KpiApiReads>();
        // Run 6 R4a (builder B4): scheduled delivery (RPT-03) and its job, the executive summary (RPT-21), the record audit packet (RPT-17)
        services.AddScoped<ExecSummaryBuilder>();
        services.AddScoped<ReportScheduleService>();
        services.AddScoped<ReportScheduleJob>();
        services.AddScoped<RecordPacketService>();
        services.AddScoped<PacketSafetyKinds>(); // Run 12 R6 (SAF-69, D11): the five Safety packet kinds read for the requester
        services.AddScoped<DataPackageBuilder>(); // Run 14 R5 (REF-56, RR21): the data package kind of the record packet
        services.AddScoped<InspectionSetPacket>(); // Run 15 R3 (REC-36, REC-37): the inspection_set kind of the record packet
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.ISignatureCopy, Wrenchwell.Modules.Retention.SignatureCopyService>(); // Run 15 R3 (REC-36): copy signatures with R1's classifier
        services.AddScoped<Wrenchwell.Modules.Reporting.Contracts.IPackRowSource, PackSignaturesSource>(); // Run 15 R3 (REC-40): pack_signatures
        services.AddScoped<ExecSummarySendService>(); // K329: the RPT-21 recorded send
        services.AddScoped<ReportExportRequestService>(); // Run 7 ONB-R7-8: queued report exports above queue_rows
        return services;
    }
}
