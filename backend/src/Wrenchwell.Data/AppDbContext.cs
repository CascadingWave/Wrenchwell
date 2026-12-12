using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wrenchwell.Data.Entities;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Data;

/// <summary>
/// The tenant data context. Connects as ww_app. Every command must run inside a tenant scope (a transaction whose first
/// statement is set_config('app.org_id', ..., true)); otherwise <see cref="TenantGuardInterceptor"/> throws
/// TenantContextRequired before any SQL is sent. RLS is the floor; the global query filter on org_id is the ceiling.
/// </summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    private IDbContextTransaction? _scopeTransaction;
    private int _unscopedDepth;

    /// <summary>The acting principal, used to stamp created_by/updated_by. Set by the host when the context is created.</summary>
    public IActorContext? Actor { get; set; }

    /// <summary>The organization of the open tenant scope, or null.</summary>
    public Guid? ScopeOrgId { get; private set; }

    public bool InTenantScope => ScopeOrgId.HasValue;

    internal bool AllowUnscoped => _unscopedDepth > 0;

    // Referenced by the global query filters; EF parameterizes it per context instance.
    private Guid FilterOrgId => ScopeOrgId ?? Guid.Empty;

    /// <summary>
    /// Opens the tenant scope: a transaction with app.org_id set locally (PDM 3.2), and app.user_id set locally to the
    /// acting person (M025, person-owned rows such as app.person_preference). app.user_id is '' when the actor is not a
    /// person of this organization (system job, service account, operator, or an actor not yet known when the scope opens),
    /// so person-owned rows are invisible to that scope. Both are set in one statement.
    /// </summary>
    public Task BeginTenantScopeAsync(Guid orgId, CancellationToken ct = default) => BeginScopeAsync(orgId, null, null, ct);

    /// <summary>
    /// Run 7 fix round 3 FR-R7-2 (ORCHESTRATOR APPROVAL of this one change to the protected tenant-scope file; K378): the same tenant scope
    /// opened at <paramref name="isolation"/>. Additive: the overload above keeps the database default (READ COMMITTED) for every caller;
    /// only ExportPlan uses this one (REPEATABLE READ, one snapshot for an export's count and read). With <paramref name="importSnapshot"/>
    /// (an id from pg_export_snapshot, held open by ExportPlan's snapshot holder) the transaction adopts that snapshot as its first statement.
    /// </summary>
    public Task BeginTenantScopeAsync(Guid orgId, System.Data.IsolationLevel isolation, CancellationToken ct, string? importSnapshot = null) =>
        BeginScopeAsync(orgId, isolation, importSnapshot, ct);

    /// <summary>The isolation level the open scope was asked for; null when it uses the default (or no scope is open).</summary>
    public System.Data.IsolationLevel? ScopeIsolation { get; private set; }

    private async Task BeginScopeAsync(Guid orgId, System.Data.IsolationLevel? isolation, string? importSnapshot, CancellationToken ct)
    {
        if (orgId == Guid.Empty) throw new TenantContextRequiredException();
        if (importSnapshot is not null && !System.Text.RegularExpressions.Regex.IsMatch(importSnapshot, "^[0-9A-Fa-f-]{1,64}$"))
            throw new ArgumentException("A snapshot id is hexadecimal digits and dashes.", nameof(importSnapshot));
        if (ScopeOrgId is { } current)
        {
            if (current != orgId) throw new InvalidOperationException("A tenant scope for a different organization is already open.");
            return;
        }

        _scopeTransaction = isolation is { } level ? await Database.BeginTransactionAsync(level, ct) : await Database.BeginTransactionAsync(ct);
        ScopeIsolation = isolation;
        ScopeOrgId = orgId;
        // the first statement of the transaction (before set_config): the snapshot id is validated above
        // SET TRANSACTION SNAPSHOT takes no bind parameter; the id was checked against ^[0-9A-Fa-f-]{1,64}$ above, so nothing else can reach the text
#pragma warning disable EF1003
        if (importSnapshot is not null) await Database.ExecuteSqlRawAsync("SET TRANSACTION SNAPSHOT '" + importSnapshot + "'", ct);
#pragma warning restore EF1003
        var userId = ScopeUserId(orgId);
        await Database.ExecuteSqlAsync($"SELECT set_config('app.org_id', {orgId.ToString()}, true), set_config('app.user_id', {userId}, true)", ct);
    }

    /// <summary>The person id for app.user_id: the actor's id only when the actor is a person of the scope's organization.</summary>
    private string ScopeUserId(Guid orgId) =>
        Actor is { ActorKind: ActorKind.User } actor && actor.OrgId == orgId && actor.ActorId != Guid.Empty ? actor.ActorId.ToString() : string.Empty;

    public async Task CommitTenantScopeAsync(CancellationToken ct = default)
    {
        if (_scopeTransaction is null) return;
        try
        {
            await _scopeTransaction.CommitAsync(ct);
        }
        finally
        {
            await EndScopeAsync();
        }
    }

    public async Task RollbackTenantScopeAsync(CancellationToken ct = default)
    {
        if (_scopeTransaction is null) return;
        try
        {
            await _scopeTransaction.RollbackAsync(ct);
        }
        finally
        {
            await EndScopeAsync();
        }
    }

    private async Task EndScopeAsync()
    {
        if (_scopeTransaction is not null) await _scopeTransaction.DisposeAsync();
        _scopeTransaction = null;
        ScopeOrgId = null;
        ScopeIsolation = null;
        ChangeTracker.Clear();
    }

    /// <summary>
    /// Pre-authentication reads of the platform registry (organization lookup by code at sign-in, PDM Decision 2
    /// "Before authentication"). Tenant tables still return nothing because RLS has no context.
    /// </summary>
    public IDisposable UnscopedRegistryRead()
    {
        _unscopedDepth++;
        return new Releaser(() => _unscopedDepth--);
    }

    public override void Dispose()
    {
        _scopeTransaction?.Dispose();
        base.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_scopeTransaction is not null) await _scopeTransaction.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        GeneratedModel.Configure(modelBuilder);
        HandWrittenModel.Configure(modelBuilder); // R5 meters: M023 columns
        HandWrittenModelR6.Configure(modelBuilder); // R6 identity: M024 team role grants
        HandWrittenModelUx1.Configure(modelBuilder); // UX1: M025 person preferences, import draft days, import discard
        HandWrittenModelC02.Configure(modelBuilder); // Run 2 C-02: M026 passkey ceremony columns
        HandWrittenModelC01.Configure(modelBuilder); // Run 2 C-01: M027 SAML provider columns, replay table
        HandWrittenModelCustody.Configure(modelBuilder); // Run 2 AST-30 / INV-29: M028 custody record, asset_class.is_portable
        HandWrittenModelWorkOrders.Configure(modelBuilder); // Run 3 R1a: M030 work order core (orders, asset lines, status events, settings, clock)
        HandWrittenModelRetentionR1b.Configure(modelBuilder); // Run 3 R1b: M032 record_type.regulated, retention_policy anchor
        HandWrittenModelRequests.Configure(modelBuilder); // Run 3 R2a: M033 requests, contacts, attachments, status history, intake links and reviewers
        HandWrittenModelRequestCategories.Configure(modelBuilder); // Run 3 R2b: M034 request categories and versions, routing rules, site queues, custom field type requirements
        HandWrittenModelTriage.Configure(modelBuilder); // Run 3 R3a: M035 comments, requester email outbox, work order attachments
        HandWrittenModelAssignmentApproval.Configure(modelBuilder); // Run 3 R3b: M036 work order assignments and approvals
        HandWrittenModelChecklists.Configure(modelBuilder); // Run 3 R4a: M037 checklist templates, work order steps, inspection records, work order and permit templates
        HandWrittenModelSignaturesSafety.Configure(modelBuilder); // Run 3 R4b: M038 signatures, safety acknowledgements, work order permits, session shared-device flag
        HandWrittenModelExecutionData.Configure(modelBuilder); // Run 3 R5a: M039 time entries and corrections, labor rates, part lines, other costs, asset status event source and order, asset line removal
        HandWrittenModelComments.Configure(modelBuilder); // Run 3 R5b: M040 comment revisions, mentions and attachments
        HandWrittenModelCloseout.Configure(modelBuilder); // Run 3 R6a: M041 closeout rounds, failure codes, asset line failure data, sealed_regulated, implicit_start
        HandWrittenModelAddenda.Configure(modelBuilder); // Run 3 R6b: M042 work order addenda and correction requests
        HandWrittenModelListsImport.Configure(modelBuilder); // Run 3 R7a: M043 broke-in override and legacy_number on work orders
        HandWrittenModelRun4Clocks.Configure(modelBuilder); // Run 4 R1a: M046 clock templates and versions, site time zone history, clock extensions and corrections, calendar exclusion columns
        HandWrittenModelRun4Pm.Configure(modelBuilder); // Run 4 R2: M047 PM schedules, versions, change proposals, triggers, targets, instances, cycles; work_order.pm_cycle_id
        HandWrittenModelRun4PmGeneration.Configure(modelBuilder); // Run 4 R3: M048 reminder log, PM KPI definitions, PM worker heartbeat
        HandWrittenModelRun4PmR4.Configure(modelBuilder); // Run 4 R4: M049 PM import batches, source cursors, instance meter state, part lines; pm_cycle reopen and correction columns, proposal provenance, PM part lines on orders
        HandWrittenModelRun4Inspections.Configure(modelBuilder); // Run 4 R5: M051 inspection instances, addenda, pre-use checks; pm_schedule.certificate_required, pm_target route stops, work_order_asset.skip_reason
        HandWrittenModelRun4Planning.Configure(modelBuilder); // Run 4 R6a: M053 schedule changes, freezes and freeze items, site freeze rules, person availability
        HandWrittenModelRun4PlanningR6b.Configure(modelBuilder); // Run 4 R6b: M054 work_order readiness override columns, qualification.is_primary
        HandWrittenModelRun4Automation.Configure(modelBuilder); // Run 4 R7: M055 automation rules, versions, runs, run actions, cursor, engine state; work_order.created_by_rule_run_id
        HandWrittenModelRun4Projects.Configure(modelBuilder); // Run 4 R8: M056 projects; work_order.project_id (membership)
        HandWrittenModelGate4Fixes.Configure(modelBuilder); // Run 4 Gate 4: M057 pm_schedule.protected_editors
        HandWrittenModelRun5Inventory.Configure(modelBuilder); // Run 5 R1: M059 units, parts, conversions, supplier numbers, storerooms and bins, settings, cost, stock ledger and balance, reservations; M060 part links on work order / PM / BOM lines, asset.measuring_instrument
        HandWrittenModelRun5InventoryR2.Configure(modelBuilder); // Run 5 R2: M061 part alternates, class suitability, attachments, stock transfers and lines, part line reviews; work_order_part_line / pm_part_line / stock_reservation columns
        HandWrittenModelRun5Purchasing.Configure(modelBuilder); // Run 5 R3: M062 vendors, contacts, insurance certificates, part vendor links, price history, part_supplier_number vendor key; M063 requisitions, decisions, purchase orders, revisions, send records, receipts, reorder heartbeat
        HandWrittenModelRun5R4.Configure(modelBuilder); // Run 5 R4: M064 count sheets and lines; M065 calibration records and points
        HandWrittenModelRun6Reporting.Configure(modelBuilder); // Run 6 R1: M069 KPI definitions, versions, targets, snapshots
        HandWrittenModelMobile.Configure(modelBuilder); // Run 8 R1: M200 mobile devices, refresh tokens, session.mobile_device_id
        HandWrittenModelMobileSync.Configure(modelBuilder); // Run 8 R2: M201 sync state, runs, quarantine, conflicts; M202 offline document marks
        HandWrittenModelPush.Configure(modelBuilder); // Run 8 R4a: M203 push registrations and push provider settings
        HandWrittenModelRun7Onboarding.Configure(modelBuilder); // Run 7 R3: M079 import_batch.column_map; M080 report export requests
        HandWrittenModelRun9Calculations.Configure(modelBuilder); // Run 9 R1: M084 calculation parameter sets, runs, recompute requests
        HandWrittenModelRun9Clocks.Configure(modelBuilder); // Run 9 R1b: M085 clock engine hooks (hour clocks, minimum wait, pauses, version changes, subject clocks, event cursor)
        HandWrittenModelRun9Reviews.Configure(modelBuilder); // Run 9 R1b: M086 review tasks, M087 calculated step, keep-running PM
        HandWrittenModelRun9Records.Configure(modelBuilder); // Run 9 R2: M089 to M093 pack records, signatures, floor acknowledgments, signature levels, attributes, pack transaction types
        HandWrittenModelRun9R3.Configure(modelBuilder); // Run 9 R3: M095 signature content, slots, assignments, attestations, external accounts, certifications, clearance rules, step-up settings, procedure authorizations
        HandWrittenModelRun9R4.Configure(modelBuilder); // Run 9 R4: M097 qualification scope, qualification requirements, visibility rules, location pack flags, flag targets, external_read scope
        HandWrittenModelRun9R5.Configure(modelBuilder); // Run 9 R5: M099 permit template versions, permit subjects and links, permit slot signatures, document approval, links, pins, controlled register, holds, acknowledgments, mothball interval
        HandWrittenModelRun9R6.Configure(modelBuilder); // Run 9 R6: M100 asset couplings, derived validity, checklist limit sets and pack-flag attachments, instruments on readings, part flag checks and warnings, timed entry plans and entries, part food grade
        HandWrittenModelRun9R7.Configure(modelBuilder); // Run 9 R7: M110 packet required items, export protections, release records, install check results, clock checks, clock template pack key, packet cover choice
        HandWrittenModelRun12SafetyR1.Configure(modelBuilder); // Run 12 R1: M113 pack record links and entries
        HandWrittenModelRun12SafetyR1d.Configure(modelBuilder); // Run 12 R1d: M115 revision waiver columns (the hand-written tables map the rest by name)
        HandWrittenModelRun12SafetyR2.Configure(modelBuilder); // Run 12 R2: M119 permit field entries (the new permit columns are mapped by the service slice)
        HandWrittenModelRun12SafetyR4.Configure(modelBuilder); // Run 12 R4: M124 and M125 columns (validity cap, evaluated_on, inspection tier, idle_since, PM basis, expiry lead)
        HandWrittenModelRun12SafetyR6.Configure(modelBuilder); // Run 12 R6: M129 columns (SDS revision label and date received, use areas, review task trigger code and reason)
        HandWrittenModelRun12SafetyR6b.Configure(modelBuilder); // Run 12 R6 part B: M130 columns (record type audit_reads, visibility rule template and owner visible, config list code, request incident)
        HandWrittenModelRun13FleetR1.Configure(modelBuilder); // Run 13 R1: M211 columns (class pack_config, hold placement stamp, meter code, template empty_allowed) and M212 asset disposal decisions
        HandWrittenModelRun13FleetR2.Configure(modelBuilder); // Run 13 R2: M213 pack site settings, M214 notification type audience and template, M215 pack record occurrence, M216 certification work order and reason, record signature entry
        HandWrittenModelRun13FleetR3.Configure(modelBuilder); // Run 13 R3: M217 retention anchor stamps and policy clock slot and class filter, M218 PM flag targets and completion sources, custom field default and class scope and pack item code, clock content stamp
        HandWrittenModelRun13FleetR4.Configure(modelBuilder); // Run 13 R4: M219 and M220 columns (qualification type basis schema and ends on deactivation, job record packet tamper check choice)
        HandWrittenModelRun13FleetR5.Configure(modelBuilder); // Run 13 R5: M221 columns (pack_record offline_unverified and client_hold_as_of)
        HandWrittenModelRun14RefrigerantR1.Configure(modelBuilder); // Run 14 R1: M224 class pack_id, M225 clock provisional state, M226 refrigerant transactions
        HandWrittenModelRun14RefrigerantR2.Configure(modelBuilder); // Run 14 R2: M227 transaction service columns and cylinder FK, M228 addenda, M229 cylinders, M230 cylinder events
        HandWrittenModelRun14RefrigerantR3.Configure(modelBuilder); // Run 14 R3: M232 clock template version glue columns, M233 calculation self-test runs, M234 refrigerant restatement pairs
        HandWrittenModelRun14RefrigerantR4.Configure(modelBuilder); // Run 14 R4: M236 pack record source_ref, M237 clock R4 glue, M238 variant cap, M239 recorded extension, M240 correction kinds, M241 work order pack item codes
        HandWrittenModelRun13bHealthcareR2.Configure(modelBuilder); // Run 13b R2: M257 clock template strict breach and setting keys, M259 timed entry area
        HandWrittenModelRun13bHealthcareR3.Configure(modelBuilder); // Run 13b R3: M261 checklist step note_required_on_range, M262 request category life-safety columns
        HandWrittenModelRun13bHealthcareR4.Configure(modelBuilder); // Run 13b R4: M263 background job progress
        HandWrittenModelRun14RefrigerantR5.Configure(modelBuilder); // Run 14 R5: M243 disposal decision for_action, M244 review task subject index
        HandWrittenModelRun14RefrigerantR6.Configure(modelBuilder); // Run 14 R6: M247 qualification type person_only, M248 qualification status history, M250 requirement any_of_group
        HandWrittenModelRun14RefrigerantR7.Configure(modelBuilder); // Run 14 R7: M255 imported refrigerant history rows
        HandWrittenModelRun14R7Qualification.Configure(modelBuilder); // Run 14 R7 (H31): M252 qualification requirement pack_provisioned
        HandWrittenModelRun15RecordsR1.Configure(modelBuilder); // Run 15 R1: M264 signature content version and meaning label, M265 signature verification runs
        HandWrittenModelRun15IdentityR2.Configure(modelBuilder); // Run 15 R2: M266 credential reset requests
        HandWrittenModelRun15R3.Configure(modelBuilder); // Run 15 R3: M268 signing locks, M269 credential checks
        HandWrittenModelRun15R4.Configure(modelBuilder); // Run 15 R4: M270 policy acknowledgments, M271 addendum signature subject
        HandWrittenModelRun15R5.Configure(modelBuilder); // Run 15 R5: M272 checklist step notify_on_skip, M273 part check notice type and pack item code
        HandWrittenModelRun15R6.Configure(modelBuilder); // Run 15 R6: M275 calibration record extension, M276 calibration point tolerance runs, M277 status event reason key, M278 PM completes calibration kind
        HandWrittenModelRun15R7.Configure(modelBuilder); // Run 15 R7: M281 review template complete_by_record, calibration record vendor certificate date and expiry (M279/M280 are CHECK-only)
        HandWrittenModelRun16Costing.Configure(modelBuilder); // Run 16 R1: M284 part_cost FIFO columns and stock_transaction.costing_method, M285 costing cut-overs, M286 cost layers, M287 layer consumptions, M288 part_valuation view (keyless)
        HandWrittenModelRun16Invoices.Configure(modelBuilder); // Run 16 R2: M289 vendor invoices, M290 vendor invoice lines
        HandWrittenModelRun18IntakeQr.Configure(modelBuilder); // Run 18 R1: M294 intake link QR token sealed for one take by any API copy
        HandWrittenModelRun18QuarantineRate.Configure(modelBuilder); // Run 18 Gate 4 (O3): M295 per-device quarantine intake counter
        // hand-written FK from M003 controls: a site is the profile of its root location node (same id)
        modelBuilder.Entity<Site>().HasOne<LocationNode>().WithOne().HasForeignKey<Site>(x => new { x.OrgId, x.Id })
            .HasPrincipalKey<LocationNode>(x => new { x.OrgId, x.Id }).OnDelete(DeleteBehavior.NoAction);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            var clr = entityType.ClrType;
            if (typeof(ITenantOwned).IsAssignableFrom(clr))
            {
                GetType().GetMethod(nameof(ApplyTenantFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .MakeGenericMethod(clr).Invoke(this, [modelBuilder]);
            }
            else if (typeof(IOptionalOrg).IsAssignableFrom(clr))
            {
                GetType().GetMethod(nameof(ApplyDualScopeFilter), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .MakeGenericMethod(clr).Invoke(this, [modelBuilder]);
            }
        }
    }

    private void ApplyTenantFilter<T>(ModelBuilder modelBuilder) where T : class, ITenantOwned
    {
        Expression<Func<T, bool>> filter = e => e.OrgId == FilterOrgId;
        modelBuilder.Entity<T>().HasQueryFilter(filter);
    }

    private void ApplyDualScopeFilter<T>(ModelBuilder modelBuilder) where T : class, IOptionalOrg
    {
        Expression<Func<T, bool>> filter = e => e.OrgId == null || e.OrgId == FilterOrgId;
        modelBuilder.Entity<T>().HasQueryFilter(filter);
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose()
        {
            _release?.Invoke();
            _release = null;
        }
    }
}

/// <summary>Operator console context (ww_operator): the platform schema only (PDM Decision 2, PLT-43).</summary>
public class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        GeneratedModel.Configure(modelBuilder);
        HandWrittenModelRun6Reporting.ConfigureOrganization(modelBuilder); // Run 6 R4: M072 org_kind and sandbox columns
        HandWrittenModelRun9R4.ConfigurePlatform(modelBuilder); // Run 9 R4: M097 pack_flag_definition.applies_to
        HandWrittenModelRun13FleetR2.ConfigurePlatform(modelBuilder); // Run 13 R2: M214 notification_type audience_role and template_key
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (entityType.GetSchema() != "platform") modelBuilder.Ignore(entityType.ClrType);
        }
    }
}
