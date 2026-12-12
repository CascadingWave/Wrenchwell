using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Modules.Access;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Tenancy;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Files;
using Wrenchwell.Modules.Files.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.Modules.Rules;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>The one composition root for data access and modules, shared by the API, Worker, Tools and tests.</summary>
public static class WrenchwellServices
{
    /// <summary>Registers everything. Returns the names of missing settings (startup validation by name only, TA 17).</summary>
    public static List<string> AddWrenchwell(this IServiceCollection services, IConfiguration cfg, string applicationName)
    {
        var db = cfg.GetSection(DatabaseOptions.Section).Get<DatabaseOptions>() ?? new DatabaseOptions();
        var problems = db.Validate().ToList();
        var keyPath = cfg["DataProtection:KeyPath"];
        if (string.IsNullOrWhiteSpace(keyPath)) problems.Add("DataProtection:KeyPath (WW_DataProtection__KeyPath)");
        // Run 18 R2 (E1b, F1963): the storage settings are checked by name; the files volume is needed only by the Local provider
        var storage = cfg.GetSection(StorageOptions.Section).Get<StorageOptions>() ?? new StorageOptions();
        problems.AddRange(storage.Validate());
        if (StorageProviders.Normalize(storage.Provider) == StorageProviders.Local && string.IsNullOrWhiteSpace(cfg["Files:Root"])) problems.Add("Files:Root (WW_Files__Root)");
        if (problems.Count > 0) return problems;

        services.AddSingleton(db);
        // SQL text stays out of logs (TA 16: no secrets or personal data in logs); EF warnings and errors still log
        services.AddLogging(l => l.AddFilter("Microsoft.EntityFrameworkCore", Microsoft.Extensions.Logging.LogLevel.Warning));
        // PLT-21 AC1/AC4: the host's per-request lines carry the raw path and query (invitation and reset tokens travel in the
        // path; a key wrongly put in a query string would be printed), so they stay below the default level
        services.AddLogging(l => l.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", Microsoft.Extensions.Logging.LogLevel.Warning)
            .AddFilter("Microsoft.AspNetCore.Routing", Microsoft.Extensions.Logging.LogLevel.Warning));
        services.Configure<Modules.Identity.IdentityOptions>(cfg.GetSection(Modules.Identity.IdentityOptions.Section));
        // C-15 (D7): the key ring is encrypted at rest when a certificate is configured; unset warns, unusable refuses to start
        var keyRing = KeyRingProtection.Apply(services.AddDataProtection().SetApplicationName("wrenchwell").PersistKeysToFileSystem(new DirectoryInfo(keyPath!)), cfg);
        if (keyRing.Problem is { } keyProblem) return [keyProblem];
        services.AddSingleton(keyRing);
        services.AddHostedService<KeyRingProtectionWarning>();

        var appConnection = db.AppConnectionString(applicationName);
        services.AddSingleton<TenantGuardInterceptor>();
        services.AddSingleton<AuditColumnsInterceptor>();
        services.AddDbContextFactory<AppDbContext>((sp, o) => o
            .UseNpgsql(appConnection)
            .AddInterceptors(sp.GetRequiredService<TenantGuardInterceptor>(), sp.GetRequiredService<AuditColumnsInterceptor>()));
        services.AddScoped(sp =>
        {
            var ctx = sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
            ctx.Actor = sp.GetRequiredService<IActorContext>();
            return ctx;
        });
        if (!string.IsNullOrWhiteSpace(db.OperatorPasswordFile))
        {
            var opConnection = db.OperatorConnectionString(applicationName + "-operator");
            services.AddDbContext<PlatformDbContext>(o => o.UseNpgsql(opConnection));
        }

        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ActorContext>();
        services.AddScoped<IActorContext>(sp => sp.GetRequiredService<ActorContext>());
        services.AddScoped<RuleLookup>();
        services.AddSingleton<RuleLookupFactory>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IRefusalAudit, Wrenchwell.Modules.Audit.RefusalAudit>(); // Run 9 R4: the refusal row of a protected change, in its own unit
        services.AddScoped<IAccessEvaluator, AccessEvaluator>();
        services.AddScoped<ITenantProvisioning, TenantProvisioning>();
        services.AddScoped<ISiteService, SiteService>();
        services.AddScoped<SignInService>();
        services.AddScoped<MobileAuthService>(); // Run 8 MR8-05 (D2): mobile token sign-in over the same verifiers
        // Run 8 K8-130 (MOB-21-AC3): ONE installation-wide ES256 offline-grant key, sealed with the Data Protection key ring in
        // a subfolder of the key path (backed up and restored with the ring; the ring itself reads only top-level key-*.xml)
        services.AddSingleton(sp => new OfflineGrantSigner(sp.GetRequiredService<IDataProtectionProvider>(),
            new DirectoryInfo(Path.Combine(keyPath!, "offline-grant")), sp.GetService<ILogger<OfflineGrantSigner>>()));
        services.AddSingleton<Wrenchwell.Modules.Mobile.Contracts.IOfflineGrantSigner>(sp => sp.GetRequiredService<OfflineGrantSigner>());
        services.AddHostedService<OfflineGrantKeyCheck>(); // K8-136 F4 (K8-131): the key is loaded at host start - an unsealable key refuses start
        services.AddScoped<Wrenchwell.Modules.Mobile.DeviceRegistryService>(); // Run 8 PLT-62
        services.AddScoped<Wrenchwell.Modules.Mobile.MobileConfigService>(); // Run 8 MOB-28, GET /mobile/config
        services.AddScoped<Wrenchwell.Modules.Mobile.MobileSyncService>(); // Run 8 R2 MR8-12/13: scope, delta, reconcile, runs
        // MobileQuarantineService is registered by the API host only: its IQuarantineReplayer lives in the API layer (D13)
        services.AddScoped<Wrenchwell.Modules.Mobile.MobileConflictService>(); // Run 8 R2 MOB-09-R8 (D11)
        services.AddScoped<Wrenchwell.Modules.Mobile.OfflineDocumentMarkService>(); // Run 8 R2 MR8-14
        services.AddScoped<MfaService>();
        services.AddScoped<PasskeyService>(); // C-02
        services.AddScoped<Wrenchwell.Modules.Identity.Contracts.ISignatureStepUp, SignatureStepUp>(); // Run 3 R4b F63: the signing step-up over the sign-in verifiers
        services.AddScoped<Wrenchwell.Modules.Identity.Contracts.ISigningPreCheck, SigningPreCheck>(); // Run 15 G4 (CSE-2): the ceremony's and the PIN path's pre-check
        services.AddSingleton<ISessionValidator, SessionService>();
        services.AddScoped<UserService>();
        services.AddScoped<PersonPreferenceService>(); // UX1 per-person preferences and recent items
        services.AddScoped<RoleService>();
        services.AddScoped<GrantCeiling>(); // the one grant ceiling shared by users, roles and teams (R6k, D91)
        services.AddScoped<Wrenchwell.Modules.Access.Contracts.IGrantCeiling>(sp => sp.GetRequiredService<GrantCeiling>()); // Run 12 RF (r1c item 1): the same ceiling for role template instances
        services.AddScoped<InvitationService>();
        services.AddScoped<PasswordPolicy>();
        services.AddScoped<AccountService>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddWrenchwellStorage(cfg); // Run 18 R2: Local (default), AzureBlob or S3 behind IFileStore
        services.AddScoped<IFileService, FileService>();
        services.AddScoped<AuditQueryService>();
        services.AddScoped<AuditChainService>();
        services.AddScoped<IAuditChain>(sp => sp.GetRequiredService<AuditChainService>());
        services.AddScoped<IRetentionStamper, RetentionStamper>();
        services.AddScoped<RetentionService>();
        // Run 9 R2 (PEN-13 to PEN-16): pack records, signature levels, the anchor registry and the pack content materializer
        services.AddScoped<PackRecordAccess>();
        services.AddScoped<PackTypeCatalog>();
        services.AddScoped<IRecordSeal, RecordSeal>();
        services.AddScoped<PackRecordSignatureLevelService>();
        services.AddScoped<IRecordTypeSignatureLevel>(sp => sp.GetRequiredService<PackRecordSignatureLevelService>());
        services.AddScoped<RetentionAnchors>();
        services.AddScoped<RetentionSlotPass>(); // Run 13 R3 (FL6, FL36): the two-clock retention pass and its slot reads
        services.AddScoped<Wrenchwell.Modules.Retention.Contracts.IRetentionSlots>(sp => sp.GetRequiredService<RetentionSlotPass>());
        services.AddScoped<IRetentionAnchorResolver>(sp => sp.GetRequiredService<RetentionAnchors>());
        services.AddScoped<PackRecordService>();
        services.AddScoped<IPackRecordAddenda>(sp => sp.GetRequiredService<PackRecordService>());
        services.AddSingleton<PackRecordIntakeRoutes>(); // Run 13 Gate 4 code review round 2 (CR2-5): filled by the PackRecordIntakeRoute registrations
        // Run 12 R1c (S5b, S5c, S22, S27): the person-only gate of regulated records, links, entries and role template instances
        services.AddScoped<RegulatedActorGate>();
        services.AddScoped<PackRecordLinkService>();
        services.AddScoped<PackRecordEntryService>();
        services.AddScoped<Wrenchwell.Modules.Access.RoleTemplateService>();
        services.AddScoped<IPackRecordSubjectGate, PackRecordSubjectGate>(); // Run 9 Gate 4 V13: a calculation run's pack record subject reads the detail rule
        services.AddScoped<Wrenchwell.Modules.Config.Contracts.IPackSwitchObserver, PackContentMaterializer>();
        services.AddScoped<AttributeRecomputeJob>(); // Run 9 R2 (PEN-17, K518): the attribute.recompute queued job kind
        services.AddWrenchwellSigningR3(); // Run 9 R3 (PEN-19 to PEN-28, AM-05): record signing by slot, step-up, certifications, identity, sign-only accounts
        services.AddWrenchwellRun15R3(); // Run 15 R3 (REC-33 to REC-35): signing locks, authenticator checks, access review
        services.AddWrenchwellRegulatedRecordsReports(); // Run 15 R4 (REC-57): the seven regulated_records report row sources
        services.AddWrenchwellRun15R4(); // Run 15 R4 (REC-47 to REC-52): training warning at grant, policy acknowledgment and its gate, signed pack addendum
        services.AddWrenchwellPeopleAccessR4(); // Run 9 R4 (PEN-29 to PEN-33, PEN-39, PEN-40): qualification scope and requirements, visibility, external read accounts, location flags
        services.AddWrenchwellPermitsDocumentsHoldsR5(); // Run 9 R5 (PEN-34 to PEN-38, PEN-31-AC8/AC9): permit engine and signature port, document pins, controlled register, holds, reminder sweeps
        services.AddWrenchwellR6(); // Run 9 R6 (PEN-41 to PEN-47): couplings, derived validity and its reminders, limit sets, readings by instrument, part checks and the hook, timed entries and missed reminders
        services.AddWrenchwellR7(cfg); // Run 9 R7 (PEN-48 to PEN-53): packet cover, export protection, release records and install checks, clock health, pack switch-off blockers, hold status
        services.AddWrenchwellSafetyR3(); // Run 12 R3 (SAF-25 to SAF-33): periodic inspection records, certification, eligible inspectors, deviations, early warnings
        services.AddWrenchwellSafetyR5(); // Run 12 R5 (SAF-37 to SAF-44): per-job lockout records, procedure exchanges, the open-at-completion and shift-end sweeps
        services.AddWrenchwellFleetR3(); // Run 13 R3 (Fleet maintenance, retention, periodic inspection)
        services.AddWrenchwellFleetR4(); // Run 13 R4 (Fleet qualification, out-of-service order, roadside, vehicle file, board)
        services.AddWrenchwellRefrigerant(); // Run 14 R1 (Pack C refrigerant): appliances, transactions, advisory, provisional clocks
        services.AddWrenchwellHealthcare(); // Run 13b R1 (Pack B2 Healthcare facilities): record rules and report sources of the pack types
        services.AddWrenchwellFood(); // Run 15 R5 (Pack D Food F2): the flag observer, the broken-part record and the three report sources
        services.AddWrenchwellCoreR5(); // Run 14 R5 (core glue): record effects, sign preconditions, flag schedules, the PM cycle guard
        services.AddWrenchwellFleetR2(); // Run 13 R2 (Fleet DVIR): pack site settings, PIN signatures, check holds, defect orders, audience notices, request intake, the driver service
        services.AddWrenchwellSafetyR6(); // Run 12 R6 part A (SAF-07, 62, 64, 68): PPE follow-ups and reminders, the retraining completion gate, SDS access
        services.AddScoped<RulesService>();
        services.AddSingleton<PackRegistry>();
        services.AddScoped<ExportService>();
        services.AddScoped<OrganizationJobs>();
        services.AddScoped<MobileTokenPurgeJob>(); // Run 8 MR8-07 (D35)
        services.AddScoped<MobileSyncPurgeJob>(); // Run 8 K8-75 (D35)
        services.AddWrenchwellConfig();
        services.AddWrenchwellPackContent(); // Run 12 R1b (F523): the pack loader, its handlers, the notice routes
        services.AddWrenchwellSafetyR1d(); // Run 12 R1d: procedures, headers, retraining tasks, the authorized-employee warning, the pin notice sweep
        services.AddPlatform(cfg);
        services.AddWrenchwellNotifications(cfg);
        services.AddWrenchwellStructure(); // R4 locations, classes, criticality
        services.AddWrenchwellAssets();
        services.AddWrenchwellMeters(); // R5 meters and readings
        services.AddWrenchwellAssetRecords(); // R5c documents, warranties, parts list, cost, class fields
        services.AddWrenchwellCustody(); // Run 2 AST-30 / INV-29 custody
        services.AddWrenchwellWork(); // Run 3 R1a work order core
        services.AddWrenchwellImports(); // R5a CSV import framework and templates
        services.AddWrenchwellLabels(cfg); // R5b labels, scanning and operator badges
        services.AddWrenchwellAutomation(); // Run 4 R7 automation rules, engine, run log, kill switch (K131)
        services.AddWrenchwellInventoryCatalogue(); // Run 5 R2 alternates, suitability, attachments, transfers
        services.AddWrenchwellPurchasing(); // Run 5 R3 vendors, requisitions, orders, receiving
        services.AddWrenchwellInventory(); // Run 5 R1 parts, units, storerooms and bins, stock ledger, labels and scan (INV-01..12)
        services.AddWrenchwellReporting(); // Run 6 R1 reporting foundation: the gate, KPI library, settings, targets, snapshots (RPT-05..08, 13, 14)
        services.AddWrenchwellInventoryImportExport(); // Run 5 R4 parts, stock levels and vendors imports; inventory and purchasing exports (INV-33)
        services.AddWrenchwellIdentityAccess(); // R6c service accounts, teams, qualifications, delegation, allow-lists, password reset
        services.AddWrenchwellCalculations(); // Run 9 R1 calculation registry, parameter sets, runs (PEN-06 to PEN-09)
        return problems;
    }
}

/// <summary>
/// Explicit per-organization unit of work for workers, tools and provisioning (PDM Decision 2 "Workers"):
/// a fresh DI scope, one transaction, app.org_id set first. No organization means TenantContextRequired (NC-8).
/// </summary>
public interface IUnitOfWork
{
    Task<T> RunAsync<T>(Guid orgId, Func<IServiceProvider, Task<T>> work, CancellationToken ct = default);
}

public sealed class UnitOfWork(IServiceScopeFactory scopes) : IUnitOfWork
{
    public async Task<T> RunAsync<T>(Guid orgId, Func<IServiceProvider, Task<T>> work, CancellationToken ct = default)
    {
        if (orgId == Guid.Empty) throw new TenantContextRequiredException();
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var actor = sp.GetRequiredService<ActorContext>();
        actor.OrgId = orgId;
        var db = sp.GetRequiredService<AppDbContext>();
        await db.BeginTenantScopeAsync(orgId, ct);
        try
        {
            var result = await work(sp);
            await db.CommitTenantScopeAsync(ct);
            return result;
        }
        catch
        {
            if (db.InTenantScope) await db.RollbackTenantScopeAsync(CancellationToken.None);
            throw;
        }
    }
}
