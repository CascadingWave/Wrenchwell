using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Imports.Contracts;
using Wrenchwell.Modules.Work;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Hosting;

/// <summary>Run 3 registrations: the Work module (R1a work order core; R2a requests and public intake; checklists and comments land here in later rounds).</summary>
public static class WorkRegistration
{
    public static IServiceCollection AddWrenchwellWork(this IServiceCollection services)
    {
        services.AddScoped<WorkAccess>();
        services.AddScoped<WorkOrderService>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.ITimelineSource, WorkOrderTimelineSource>(); // Run 13 R3 (FLT-19 AC2): completed orders on the asset timeline
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.ITimelineSource, PartsUsedTimelineSource>(); // Run 15 R5 (FDA-09-AC1): issued parts on the asset timeline
        services.AddScoped<WorkOrderPartRelease>(); // R7a F129: a cancel releases the planned part lines
        services.AddScoped<WorkOrderBulk>(); // R7a F123: the bulk evaluator (spec 10.2)
        services.AddScoped<WorkExports>(); // R7a F124: the work order and request list CSV
        services.AddScoped<IScheduleFreezePoint, Wrenchwell.Modules.Scheduling.ScheduleFreezePoint>(); // Run 4 R6a (K105, spec 6.1): the first real freeze point replaces NoScheduleFreezePoint
        services.AddScoped<IImportTemplate, WorkOrderImportTemplate>(); // R7a F130: historical import of Closed work orders
        services.AddScoped<WorkOrderSettingsService>();
        services.AddScoped<WorkOrderLookupService>(); // R1b contract 9: add-form lookups and asset search
        services.AddScoped<DeadlineClocks>(); // Run 4 R1b PMS-21: deadline clocks on orders
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.IDisposalGuard, RegulatedClockDisposalGuard>(); // Run 13 R1 (FL5)
        // Run 4 R2: PM schedules (Modules.Scheduling) and their port into work orders (Modules.Work implements it)
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmOrderPort, PmOrderPort>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.PmScheduleService>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmScheduleService>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.PmScheduleService>());
        // Run 4 R3: generation, completion, reminders; the ONE order creation path for generated orders and the transition listeners (D2)
        services.AddScoped<IWorkOrderGenerator>(sp => sp.GetRequiredService<WorkOrderService>());
        services.AddScoped<IWorkOrderTransitionListener, Wrenchwell.Modules.Scheduling.PmCompletionListener>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.PmGenerator>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmGenerator>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.PmGenerator>());
        // Run 4 R4: meter forecast, parts forecast, skipped task group (K53, K58, K60); CSV export and import (K61); the parts port (K51)
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmPlanning>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.PmGenerator>());
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmImportExport>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.PmScheduleService>());
        services.AddScoped<Wrenchwell.Modules.Scheduling.PmCycleCauseScope>();
        // Run 5 R2 (D18, O9): the inventory adapter is the ONE registration of the PM parts port (NoPmPartsEvents stays as a class only)
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmPartsEvents, Wrenchwell.Modules.Inventory.InventoryPmPartsEvents>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IReminderService, Wrenchwell.Modules.Scheduling.ReminderService>();
        // Run 4 R5: the inspection tracker and pre-use checks (Modules.Scheduling) and their corrective-order port into work orders (Modules.Work implements it)
        services.AddScoped<Wrenchwell.Modules.Scheduling.InspectionService>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IInspectionService>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.InspectionService>());
        services.AddScoped<IInspectionOrderPort>(sp => sp.GetRequiredService<WorkOrderService>());
        services.AddScoped<ICorrectiveWorkOrders>(sp => sp.GetRequiredService<WorkOrderService>()); // Run 12 R6 (SAF-66, D8): the corrective order of a pack record, as the person
        services.AddScoped<IWorkOrderRulePort>(sp => sp.GetRequiredService<WorkOrderService>()); // Run 4 R7 (K135): the automation actions port into work orders
        // Run 4 R6a: planning (schedule command, board, availability, frozen week; K100-K110) and its port into work orders (Modules.Work implements it)
        services.AddScoped<IWorkOrderSchedulePort>(sp => sp.GetRequiredService<WorkOrderService>());
        services.AddScoped<IWorkOrderReadinessPort>(sp => sp.GetRequiredService<WorkOrderService>()); // Run 4 R6b (K121, K125): readiness and qualification port of planning
        services.AddScoped<Wrenchwell.Modules.Scheduling.PlanningService>();
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPlanningService>(sp => sp.GetRequiredService<Wrenchwell.Modules.Scheduling.PlanningService>());
        services.AddScoped<ScheduleFreezeJobs>();
        services.AddScoped<PmGenerationJobs>();
        services.AddScoped<ReminderJobs>();
        services.AddScoped<WorkOrderClocks>(); // R1b WOM-06: the response clock
        services.AddScoped<WorkOrderClockBreach>();
        services.AddScoped<WorkOrderClockJobs>();
        services.AddScoped<HourClockSweep>(); // Run 9 R1b PEN-02: hour warnings, breach and escalation
        services.AddScoped<HourClockJobs>();
        services.AddScoped<ClockEventStarter>(); // Run 9 R1b PEN-07 (K505): clocks started, paused and resumed by events
        services.AddScoped<ClockTemplateImpactService>(); // Run 14 R3 (REF-35): GET /clocks/templates/{code}/impact (read only)
        services.AddScoped<ClockEventStarterJob>();
        services.AddScoped<ReviewTaskService>(); // Run 9 R1b PEN-10: review tasks with a due clock (queue by role and site)
        services.AddScoped<IProvisionalClockPort, ProvisionalClockPort>(); // Run 14 R1 (REF-03, RR14): provisional review-task clocks (start, decide, daily list)
        services.AddScoped<IReviewTaskEngine>(sp => sp.GetRequiredService<ReviewTaskService>()); // Run 12 R3: completion, renewal and per-person tasks for the record services
        // Run 14 R4 (REF-36 to REF-40, REF-46; spec 4.3, 4.7, 4.8): the R4 clock ports (person-only cores, governance from data) and the overdue notifier
        services.AddScoped<ClockR4Guard>();
        services.AddScoped<ClockCorrectionService>();
        services.AddScoped<ClockVariantService>();
        services.AddScoped<IClockCorrections>(sp => sp.GetRequiredService<ClockCorrectionService>());
        services.AddScoped<IClockVariants>(sp => sp.GetRequiredService<ClockVariantService>());
        services.AddScoped<RecordedClockExtensionService>();
        services.AddScoped<IRecordedClockExtensions>(sp => sp.GetRequiredService<RecordedClockExtensionService>());
        services.AddScoped<SubjectClockPorts>();
        services.AddScoped<IReviewClockStarter>(sp => sp.GetRequiredService<SubjectClockPorts>());
        services.AddScoped<ISubjectClocks>(sp => sp.GetRequiredService<SubjectClockPorts>());
        services.AddScoped<SubjectClockViews>();
        services.AddScoped<ISubjectClockViews>(sp => sp.GetRequiredService<SubjectClockViews>());
        services.AddScoped<OverdueClockNotifier>();
        services.AddScoped<Wrenchwell.Hosting.OverdueClockNotifierJob>();

        // R3b: assignment and the queue, qualification warnings, approvals, work order notices and their jobs (WOM-09, 11, 33a, 34)
        services.AddScoped<WorkOrderNotices>();
        services.AddScoped<WorkOrderOverdue>();
        services.AddScoped<WorkOrderOverdueJobs>();
        services.AddScoped<ApprovalLapse>();
        services.AddScoped<ApprovalLapseJobs>();
        services.AddScoped<AssigneeDeactivation>();
        services.AddScoped<AssigneeDeactivatedJobs>();
        services.AddScoped<IUserDeactivationListener, AssigneeDeactivationWatch>(); // AS5: flagged in the deactivation's transaction

        // R4a: checklist templates and versions, work order and permit templates, steps on orders, follow-up, inspection records (WOM-13, 14, 48)
        services.AddScoped<ChecklistTemplateService>();
        services.AddScoped<WorkOrderTemplateService>();
        services.AddScoped<ClockTemplateService>(); // Run 4 R1a PEN-01
        services.AddScoped<IClockTemplateService>(sp => sp.GetRequiredService<ClockTemplateService>());
        services.AddScoped<WorkOrderStepService>();

        // R4b: signatures (D9), the safety panel, permits and the start gate, the permit expiry job, the technician's My work (WOM-16, 25, 26, 27, 51; MOB-26)
        services.AddScoped<WorkSideEffects>();
        services.AddScoped<SignatureService>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IWorkSignatureContent, WorkSignatureContent>(); // Run 15 R1 (REC-12): step content for the bulk verify
        services.AddScoped<ISigningCeremony>(sp => sp.GetRequiredService<SignatureService>()); // Run 9 R2: the pack record ceremony (PEN-13, PEN-14)
        services.AddScoped<PermitExpiry>();
        services.AddScoped<PermitExpiryJobs>();

        // R5a: time entries and corrections, downtime from the order, the parts placeholder and other costs, order files and photos (WOM-12, 17, 19, 21, 22, 23; MOB-09)
        services.AddScoped<TimeEntryService>();
        services.AddScoped<CloseoutService>(); // Run 3 R6a: completion, verification, close, seal, cost, out of service
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IReleasePendingReader, Wrenchwell.Modules.Work.ReleasePendingReader>(); // Run 15 R6 (FDA-13, RC11): the release-pending read
        // Run 15 R7 (FDA-33, FDA-35, FDA-36; RC8): the savepointed observer calls and the review task record port
        services.AddScoped<Wrenchwell.Modules.Work.WorkFailureObservers>();
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IReviewTaskRecordPort>(sp => sp.GetRequiredService<ReviewTaskService>());
        // Run 15 R6 (FDA-25, PD26, RC2): a calibration PM completes from the approved calibration record (the port Inventory calls in the approving unit)
        services.AddScoped<Wrenchwell.Modules.Scheduling.Contracts.IPmCalibrationCompletion, Wrenchwell.Modules.Scheduling.PmCalibrationCompletion>();
        services.AddScoped<FailureCodeService>(); // Run 3 R6a: failure lists (F97)
        services.AddScoped<CloseoutSettingsService>(); // Run 3 R6a: closeout settings as organization rule data (spec 7)
        services.AddScoped<AddendumService>(); // Run 3 R6b: addenda of sealed orders (F105, F106)
        services.AddScoped<CorrectionRequestService>(); // Run 3 R6b: correction requests (F107)
        services.AddScoped<FollowUpService>(); // Run 3 R6b: follow-ups (F109, F116)
        services.AddScoped<RetentionBannerService>(); // Run 3 R6b: the retention banner (F110)
        services.AddScoped<LaborRateService>(); // Run 3 R6b: labour rate versions (F111)
        services.AddScoped<WorkOrderDowntimeService>();
        services.AddScoped<ProjectService>(); // Run 4 R8: projects (WOM-61, WOM-62, WOM-63)
        services.AddScoped<PartLineService>();
        services.AddScoped<Wrenchwell.Modules.Inventory.Contracts.IDirectPurchaseCost, DirectPurchaseCost>(); // Run 5 R3 (INV-18): direct purchase cost to one order
        services.AddScoped<Wrenchwell.Modules.Work.Contracts.IWorkOrderParts>(sp => sp.GetRequiredService<PartLineService>()); // F70: the inventory seam (Run 5)
        services.AddScoped<OtherCostService>();
        services.AddScoped<WorkOrderFileService>();

        // R2a: requests core and public intake
        services.AddScoped<RequestService>();
        services.AddScoped<PublicIntakeService>();
        services.AddScoped<IntakeLinkService>();
        services.AddScoped<IntakeFormTokens>();
        services.AddScoped<IntakeQrOnce>(); // Run 18 R1 (FX18-2): the token lives in app.intake_link_qr_once (any API copy), so it is per request
        services.AddScoped<IUserDeactivationListener, IntakeReviewerWatch>(); // spec 5.2: auto-disable when reviewers fall below the minimum
        services.AddScoped<RequestJobs>();

        // R2b: request categories, routing, work order custom field requirements
        services.AddScoped<RequestCategoryService>();
        services.AddScoped<RequestRouter>();
        services.AddScoped<RequestRoutingService>();
        services.AddScoped<WorkOrderCustomFields>();
        services.AddSingleton<IImageCleaner, ImageCleaner>();

        // R3a: triage, comments, conversion, duplicates, safety escalation, the requester email outbox, purge audit, asset history
        services.AddScoped<RequestGate>();
        services.AddScoped<RequestNotices>();
        services.AddScoped<RequestComments>();
        // R5b: one comment service for requests and work orders (thread reads, mentions, notices; F76-F81)
        services.AddScoped<CommentViews>();
        services.AddScoped<CommentMentions>();
        services.AddScoped<CommentNotices>();
        services.AddScoped<CommentService>();
        services.AddScoped<RequestTriageService>();
        services.AddScoped<RequestConversion>();
        services.AddScoped<RequestDuplicates>();
        services.AddScoped<RequestSafetyEscalation>();
        services.AddScoped<ContactMailSender>();
        services.AddScoped<ContactMailJobs>();
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IPurgeObserver, RequestPurgeObserver>();
        services.AddScoped<Wrenchwell.Modules.Assets.Contracts.ITimelineSource, RequestDuplicateTimelineSource>();
        // F26: fail closed by default; the holding scanner only when Files:AnonymousScanner=hold (test and development, never a deploy default).
        // Read when first resolved, so a host's own configuration (environment or test host settings) decides.
        services.AddSingleton<IMalwareScanner>(sp =>
            string.Equals(sp.GetRequiredService<IConfiguration>()[HoldingScanner.Setting], HoldingScanner.HoldValue, StringComparison.OrdinalIgnoreCase)
                ? new HoldingScanner()
                : new NoScannerConfigured());
        return services;
    }
}
