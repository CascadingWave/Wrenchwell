using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Retention;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>
/// Background work per organization (PDM Decision 2 "Workers"): the Worker reads active organizations from the
/// registry, then runs one unit of work per organization. Queued jobs (complete exports) run first; the nightly set
/// (seal closed days, verify the chain, retention eligibility) runs once per business day and is recorded as a
/// background job; a chain break or any failure leaves a failed job record with the detail.
/// </summary>
public sealed class OrganizationJobs(IServiceScopeFactory scopes, IUnitOfWork uow, ILogger<OrganizationJobs> log, IClock clock)
{
    public const string NightlyKind = "nightly_records";

    public async Task<IReadOnlyList<Guid>> ActiveOrganizationsAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var _ = db.UnscopedRegistryRead();
        return await db.Set<Organization>().Where(o => o.Status == "active").Select(o => o.Id).ToListAsync(ct);
    }

    public async Task RunCycleAsync(CancellationToken ct)
    {
        var orgs = await ActiveOrganizationsAsync(ct);
        await RunQueuedFairAsync(orgs, ct); // R6d PLT-49 AC3: queued jobs round robin across organizations
        foreach (var org in orgs)
        {
            await RunNightlyIfDueAsync(org, force: false, ct);
            await ReleaseRecordJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R7 PEN-50: the running release recorded once per version, then its self-check (every cycle, idempotent)
            await ClockHealthJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R7 PEN-51: the host clock against the database clock every clock.check_interval_minutes (no egress)
            await NotificationJobs.RunInScopeAsync(scopes, org, ct);
            await WarrantyAlertJobs.RunInScopeAsync(scopes, org, ct); // R5c: warranty expiry alert, once per business day (AST-21)
            await ImportDraftExpiryJobs.RunInScopeAsync(scopes, org, ct); // UX1: unfinished imports past the draft lifetime, once per business day
            await SamlReplayPurgeJobs.RunInScopeAsync(scopes, org, ct); // Run 2 C-01: replay rows past expires_at
            await CustodyOverdueJobs.RunInScopeAsync(scopes, org, ct); // Run 2 AST-30: overdue custody flags, reminders and escalation (every cycle, idempotent)
            await WorkOrderClockJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R1b WOM-06: response clock breaches (every cycle, idempotent)
            if (HourClockJobs.IsDue(org, clock.UtcNow)) await HourClockJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R1b PEN-02 (K506): hour clock warnings, breaches, escalations (every clocks.engine hour_check_minutes, idempotent)
            await RequestJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R2a fn-wrq-expiry: T20 unconfirmed requests, L6 link expiry (every cycle, idempotent)
            await ContactMailJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R3a F40: the requester email outbox (every cycle; retry with backoff)
            await AssigneeDeactivatedJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R3b AS5: assignments of deactivated people (every cycle, idempotent)
            await ApprovalLapseJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R3b AP6: after-the-fact approval windows passed (every cycle, idempotent)
            await WorkOrderOverdueJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R3b WOM-33: overdue notices, once per order per site date (every cycle)
            await PermitExpiryJobs.RunInScopeAsync(scopes, org, ct); // Run 3 R4b spec 8: permits expired while in progress (every cycle, idempotent)
            await PermitReminderJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R5 PEN-34-AC4: permit expiry reminders, once per permit and lead time (every cycle, idempotent)
            await PermitProgramReviewJobs.RunInScopeAsync(scopes, org, ct); // Run 12 R2c SAF-49-AC4: permit program review reminders, one notice per site per day (every cycle, idempotent)
            await ControlledDocumentReminderJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R5 PEN-36-AC2 (K536): controlled document review reminders, once per row and lead day (every cycle, idempotent)
            await DocumentEffectiveRevisionJob.RunInScopeAsync(scopes, org, ct); // Run 13b Gate 4 CSE-5: approved procedure revisions become current on their effective date at the site (every cycle, idempotent), before the revision notices
            await ProcedureRevisionNoticeJob.RunInScopeAsync(scopes, org, ct); // Run 12 R1d SAF-20-AC2 (F519): a newer approved procedure revision on a started order, once per order, revision and supervisor (every cycle, idempotent)
            await DerivedValidityJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R6 PEN-42-AC3: valid-through reminders, once per row, threshold and recipient (every cycle, idempotent)
            await TimedEntryReminderJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R6 PEN-47-AC2: missed timed entries, once per plan slot (every cycle, idempotent)
            await ExternalAccountExpiryJobs.RunInScopeAsync(scopes, org, ct); // Run 9 R3 PEN-25 (K526): sign-only accounts past their expiry are expired and their users deactivated (every cycle, idempotent)
            await QualificationExpiringJobs.RunInScopeAsync(scopes, org, ct);
            await CredentialCheckJobs.RunInScopeAsync(scopes, org, ct); // Run 15 R3 REC-34: authenticator checks inserted once per interval and lapsed once (pack on, interval set; idempotent)
            await AccessReviewDueJobs.RunInScopeAsync(scopes, org, ct); // Run 15 R3 REC-35: the access review due notice once per cycle (a person starts the review)
            await QualificationRequirementRepairJob.RunInScopeAsync(scopes, org, ct); // Run 14 R7 FX14-5-AC3: stored pack requirements on block at a point other than signing set back to warn (every cycle, idempotent: a conditional update) // Run 9 R4 K529 (WOM-11-AC3): qualification_expiring once per qualification and expiry (every cycle, idempotent)
            await CalculationRecomputeJob.RunInScopeAsync(scopes, org, ct); // Run 9 R1 PEN-09: late series entries recomputed in occurred-at order (every cycle, idempotent)
            await ClockEventStarterJob.RunInScopeAsync(scopes, org, ct); // Run 9 R1b PEN-07 (K505): clocks started, paused and resumed by events after the cursor (every cycle, idempotent), after the recompute
            await OverdueClockNotifierJob.RunInScopeAsync(scopes, org, ct); // Run 14 R4 REF-37: the repeating overdue notice of regulated review-task clocks, one claim per slot and recipient (notify only, every cycle, idempotent)
            await InspectionEarlyWarningJob.RunInScopeAsync(scopes, org, ct); // Run 12 R3 SAF-25, SAF-27: inspection clock reminders and the no-eligible-inspector warning, once per lead (every cycle, idempotent)
            await OpenLockoutJobs.RunInScopeAsync(scopes, org, ct); // Run 12 R5 SAF-44: open lockout records on finished work orders, once per record and site-local day (notify only, every cycle, idempotent)
            await RefrigerantProvisionalDigestJobs.RunInScopeAsync(scopes, org, ct); // Run 14 R1 REF-03: open provisional clocks, one notice per approver, site and local day (notify only, idempotent)
            await ContractorDocumentationReminderJobs.RunInScopeAsync(scopes, org, ct); // Run 14 R2 REF-11: contractor documentation reminders, once per transaction (notify only, idempotent)
            await HealthcareImpairmentInternalLimitJobs.RunInScopeAsync(scopes, org, ct); // Run 13b R2 HCF-21-AC4: the internal limit notice of an open impairment, once per record (notify only, idempotent)
            await RestatementNoticeJob.RunInScopeAsync(scopes, org, ct); // Run 14 R3 REF-24: restatement pairs, restated notices and candidates after the recompute (every cycle, idempotent by the run pair)
            await ExceedanceCandidateJob.RunInScopeAsync(scopes, org, ct); // Run 14 R4 REF-36 case b: one confirm task per recompute-found exceedance (system job, idempotent by the root)
            await ExceedanceRestatementJob.RunInScopeAsync(scopes, org, ct); // Run 14 R4 REF-36 cases a and c: flag, one task and a notice per restatement row (never moves a clock, F1398)
            await LockoutShiftJobs.RunInScopeAsync(scopes, org, ct); // Run 12 R5 SAF-42: no responsible at the site calendar's shift end, once per record and shift end (notify only, every cycle, idempotent)
            // Run 4 R3: PM generation (the generator keeps the sweep_minutes interval; LockTaken false = not swept now) and, after a sweep, the reminders
            await ScheduleFreezeJobs.RunInScopeAsync(scopes, org, ct); // Run 4 R6a K105: the frozen week (create, freeze at its moment, elapse) before the sweep, so a PM generated into a frozen week is flagged
            var sweep = await PmGenerationJobs.RunInScopeAsync(scopes, org, ct);
            if (sweep is { LockTaken: true }) await ReminderJobs.RunInScopeAsync(scopes, org, ct);
            await AutomationJobs.RunInScopeAsync(scopes, org, ct); // Run 4 R7 (K131): the automation engine, after the PM sweep and the reminders (their events are in the feed next cycle)
            await InventoryReorderJobs.RunInScopeAsync(scopes, org, ct); // Run 5 R3 (INV-20): the reorder sweep (keeps its own sweep_minutes interval; drafts only, no outside call)
            await InventoryCountPlanJob.RunInScopeAsync(scopes, org, ct); // Run 5 R4 (K232): tier count sheets at period start (once per business day, idempotent by period key)
            await InventoryBalanceCheckJob.RunInScopeAsync(scopes, org, ct); // Run 5 R4 (K235): the nightly balance check (reports only, never rewrites a balance)
            await InventoryDailySweepJobs.RunInScopeAsync(scopes, org, ct); // Run 5 R4 (K236): reservation aging, transfer aged digest, criticality recompute (daily)
            await KpiSnapshotJob.RunInScopeAsync(scopes, org, ct); // Run 6 R1 (RPT-07): KPI snapshots of closed periods and the repair pass (daily, after reporting.snapshot.hour)
            await ReportScheduleJob.RunInScopeAsync(scopes, org, ct); // Run 6 R4a (RPT-03, RPT-21): scheduled deliveries, after the snapshots (claim row first; per-schedule unit of work and catch)
            await WebhookEmitJob.RunInScopeAsync(scopes, org, ct); // Run 6 R4a (PLT-30): signed webhook events after each subscription cursor (every cycle, idempotent; pulled, never pushed)
            await MobileTokenPurgeJob.RunInScopeAsync(scopes, org, ct); // Run 8 MR8-07 (D35): refresh tokens past retention, through the SECURITY DEFINER purge (every cycle, idempotent)
            await MobileSyncPurgeJob.RunInScopeAsync(scopes, org, ct); // Run 8 K8-75 (D35): finished sync runs and retired-device sync state past retention (every cycle, idempotent)
            await ExpireReportExportsAsync(org, ct); // Run 7 ONB-R7-8: queued report exports past export_retention_days (every cycle, idempotent)
            await ClearExpiredReportExportContentAsync(org, ct); // Run 7 fix round 3 FR-R7-1: the stored content of expired exports (legal holds respected)
        }
    }

    public async Task RunQueuedAsync(Guid org, CancellationToken ct)
    {
        foreach (var jobId in await QueuedAsync(org, ct)) await RunJobAsync(org, jobId, ct);
    }

    /// <summary>
    /// Job fairness between organizations (PLT-49 AC3): the queued jobs of every organization are taken in turns, one job
    /// per organization per turn, oldest first within an organization. A large backlog of one organization therefore delays
    /// another organization's job by at most one job of each other organization, never by the whole backlog. Returns the
    /// order in which the jobs ran (organization, job).
    /// </summary>
    public async Task<IReadOnlyList<(Guid Org, Guid Job)>> RunQueuedFairAsync(IReadOnlyList<Guid> orgs, CancellationToken ct)
    {
        var queues = new List<(Guid Org, Queue<Guid> Jobs)>();
        foreach (var org in orgs) queues.Add((org, new Queue<Guid>(await QueuedAsync(org, ct))));
        var ran = new List<(Guid Org, Guid Job)>();
        while (queues.Any(q => q.Jobs.Count > 0))
        {
            foreach (var (org, jobs) in queues.Where(q => q.Jobs.Count > 0))
            {
                var jobId = jobs.Dequeue();
                await RunJobAsync(org, jobId, ct);
                ran.Add((org, jobId));
            }
        }

        return ran;
    }

    private Task<List<Guid>> QueuedAsync(Guid org, CancellationToken ct) =>
        uow.RunAsync(org, sp => sp.GetRequiredService<AppDbContext>().Set<BackgroundJobRecord>()
            .Where(j => j.Status == "queued").OrderBy(j => j.QueuedAt).ThenBy(j => j.Id).Select(j => j.Id).ToListAsync(ct), ct);

    /// <summary>Runs one queued job on its own record (a retried job keeps its one outcome record, PLT-06 AC4).</summary>
    private async Task RunJobAsync(Guid org, Guid jobId, CancellationToken ct)
    {
        var kind = await uow.RunAsync(org, sp => sp.GetRequiredService<AppDbContext>().Set<BackgroundJobRecord>()
            .Where(j => j.Id == jobId && j.Status == "queued").Select(j => j.JobKind).SingleOrDefaultAsync(ct), ct);
        if (kind is null) return; // cancelled or taken meanwhile
        if (!await ClaimAsync(org, jobId, ct)) return; // code review round 1 (2): a cancel (or another runner) won between the read and the claim
        if (kind == NightlyKind)
        {
            // R6d PLT-06 AC4: a failed nightly records job retried from the monitor runs the same set again on the same record
            await RunNightlyOnRecordAsync(org, jobId, ct);
            return;
        }

        try
        {
            await uow.RunAsync(org, async sp =>
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.Id == jobId, ct);
                SystemJob(sp, job.JobKind);
                if (job.JobKind == "tenant_full_export") await sp.GetRequiredService<ExportService>().RunTenantFullAsync(job.RelatedId!.Value, ct);
                else if (job.JobKind == Wrenchwell.Modules.Reporting.Contracts.ReportingDeliveryKinds.RecordPacket) await sp.GetRequiredService<Wrenchwell.Modules.Reporting.RecordPacketService>().RunAsync(job.Id, ct); // Run 6 R4a RPT-17
                else if (job.JobKind == Run7OnboardingValues.ExportJobKind) await sp.GetRequiredService<Wrenchwell.Modules.Reporting.ReportExportRequestService>().RunAsync(job.Id, ct); // Run 7 ONB-R7-8: queued report export
                else if (job.JobKind == Run9RecordValues.AttributeRecomputeJobKind) await sp.GetRequiredService<AttributeRecomputeJob>().RunAsync(job.RelatedType, job.RelatedId, ct); // Run 9 R2 (PEN-17, K518)
                else throw new InvalidOperationException($"unknown job kind {job.JobKind}");
                return 0;
            }, ct);
            await SetStatusAsync(org, jobId, "succeeded", null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Background job {JobId} failed for organization {OrgId}: {ErrorType}", jobId, org, ex.GetType().Name); // G4 CSE-R5-48: error type only, never the message or stack
            await SetStatusAsync(org, jobId, "failed", Truncate(ex.Message), ct);
            if (kind == Wrenchwell.Modules.Reporting.Contracts.ReportingDeliveryKinds.RecordPacket) await PacketFailedAsync(org, jobId, ex.GetType().Name, ct); // Run 6 R4a: reporting.packet.failed
            if (kind == Run7OnboardingValues.ExportJobKind) // Run 7 ONB-R7-8: the request failed with its code (access_changed, export_too_large, ...), reporting.export.failed
                await ReportExportFailedAsync(org, jobId, ex is Wrenchwell.Modules.Reporting.ReportExportFailedException f ? f.Code : Wrenchwell.Modules.Reporting.Contracts.ReportExportValues.ExportFailed, ct);
        }
    }

    /// <summary>Run 6 R4a (RPT-17): one reporting.packet.failed with the error type only, in its own unit of work.</summary>
    private async Task PacketFailedAsync(Guid org, Guid jobId, string errorType, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, Wrenchwell.Modules.Reporting.Contracts.ReportingDeliveryKinds.RecordPacket);
                await sp.GetRequiredService<Wrenchwell.Modules.Reporting.RecordPacketService>().FailedAsync(jobId, errorType, ct);
                return 0;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Packet failure event not written for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);
        }
    }

    /// <summary>Run 7 ONB-R7-8: the failed queued export recorded in its own unit of work (the job's own was rolled back: no file, no created event).</summary>
    private async Task ReportExportFailedAsync(Guid org, Guid jobId, string code, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, Run7OnboardingValues.ExportJobKind);
                await sp.GetRequiredService<Wrenchwell.Modules.Reporting.ReportExportRequestService>().FailedAsync(jobId, code, ct);
                return 0;
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Report export failure not recorded for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);
        }
    }

    /// <summary>Run 7 ONB-R7-8: ready queued report exports past expires_at become expired (every cycle, idempotent; the stored content is cleared by ClearExpiredReportExportContentAsync).</summary>
    public async Task ExpireReportExportsAsync(Guid org, CancellationToken ct)
    {
        try
        {
            await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, Run7OnboardingValues.ExportJobKind);
                return await sp.GetRequiredService<Wrenchwell.Modules.Reporting.ReportExportRequestService>().ExpireDueAsync(ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Report export expiry sweep failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Run 7 fix round 3 FR-R7-1: the stored content of expired queued report exports is cleared (rule reporting.export content_clear_days;
    /// legal holds respected; the request rows stay; one counts-only audit event per sweep). Every cycle, idempotent, its own unit of work.
    /// </summary>
    public async Task ClearExpiredReportExportContentAsync(Guid org, CancellationToken ct)
    {
        try
        {
            // phase 1: stamp and audit in one unit of work (committed); phase 2: remove the stamped bytes (CSE-FR3-6: never before the commit;
            // a failed removal is found again by the next sweep)
            await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, Run7OnboardingValues.ExportJobKind);
                return await sp.GetRequiredService<Wrenchwell.Modules.Reporting.ReportExportRequestService>().ClearExpiredContentAsync(ct);
            }, ct);
            // item C: removal passes (each its own unit of work, at most 200 files) until a pass removes fewer than 200, at most 20 passes
            for (var pass = 0; pass < 20; pass++)
            {
                var removed = await uow.RunAsync(org, async sp =>
                {
                    SystemJob(sp, Run7OnboardingValues.ExportJobKind);
                    return await sp.GetRequiredService<Wrenchwell.Modules.Files.Contracts.IFileService>()
                        .RemoveClearedContentAsync(Wrenchwell.Modules.Reporting.Contracts.ReportExportValues.AttachedType, ct);
                }, ct);
                if (removed < 200) break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Report export content sweep failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name);
        }
    }

    /// <summary>Seal, verify and eligibility, once per business day (or now when forced). Returns the job record id.</summary>
    public async Task<Guid?> RunNightlyIfDueAsync(Guid org, bool force, CancellationToken ct)
    {
        var jobId = await uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            // Run 18 R1 (E1c FX18-4, F1956): two Workers, or the Worker and the API's forced run, never both start today's run: the check and
            // the insert hold one per-organization transaction lock (released at commit)
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"nightly:" + org.ToString("N")}, 0))", ct);
            var today = await BusinessDate.TodayAsync(db, ct);
            var last = await db.Set<BackgroundJobRecord>().Where(j => j.JobKind == NightlyKind).OrderByDescending(j => j.QueuedAt).FirstOrDefaultAsync(ct);
            if (!force && last is not null && await BusinessDate.DateOfAsync(db, last.QueuedAt, ct) == today) return (Guid?)null;
            var job = new BackgroundJobRecord { OrgId = org, Id = Ids.New(), JobKind = NightlyKind, Status = "running", QueuedAt = clock.UtcNow, StartedAt = clock.UtcNow, Attempts = 1 };
            db.Add(job);
            await db.SaveChangesAsync(ct);
            return job.Id;
        }, ct);
        if (jobId is null) return null;
        await RunNightlyOnRecordAsync(org, jobId.Value, ct);
        return jobId;
    }

    /// <summary>Seal, verify and eligibility on one job record; every step is safe to run again (seal skips sealed days).</summary>
    private async Task RunNightlyOnRecordAsync(Guid org, Guid jobId, CancellationToken ct)
    {
        try
        {
            var outcome = await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, NightlyKind);
                var chain = sp.GetRequiredService<AuditChainService>();
                var sealedDays = await chain.SealAsync(ct);
                var v = await chain.VerifyAsync(ct);
                var (eligible, held, released) = await sp.GetRequiredService<RetentionService>().RunEligibilityAsync(ct);
                return (sealedDays, v, eligible, held, released);
            }, ct);
            // Run 15 R1 (REC-12, PD17): every signature of both stores after the chain verify, in its own unit (its run row and audit row commit
            // with it); a mismatch sets the job failed exactly as a chain break does, the message naming counts only (never record content)
            var signatures = await uow.RunAsync(org, async sp =>
            {
                SystemJob(sp, NightlyKind);
                return await sp.GetRequiredService<Wrenchwell.Modules.Retention.Contracts.ISignatureIntegrity>()
                    .VerifyAllAsync(Wrenchwell.Data.Entities.Run15RecordsR1Values.TriggerJob, ct);
            }, ct);
            if (outcome.v.Result != "intact")
            {
                log.LogError("Audit chain break for organization {OrgId} at seq {Seq}", org, outcome.v.BreakSeq);
                await SetStatusAsync(org, jobId, "failed", $"Audit chain break at sequence {outcome.v.BreakSeq}: {outcome.v.Detail}", ct);
            }
            else if (signatures.MismatchCount > 0)
            {
                log.LogError("Signature mismatch for organization {OrgId}: {Mismatches} of {Checked}", org, signatures.MismatchCount, signatures.Checked);
                await SetStatusAsync(org, jobId, "failed",
                    $"Signature verification: {signatures.MismatchCount} of {signatures.Checked} signatures do not verify ({string.Join(", ", signatures.Counts.Where(c => c.Value > 0).Select(c => $"{c.Key} {c.Value}"))}).", ct);
            }
            else
            {
                await SetStatusAsync(org, jobId, "succeeded", null, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError("Nightly records job failed for organization {OrgId}: {ErrorType}", org, ex.GetType().Name); // G4 CSE-R5-48: error type only
            await SetStatusAsync(org, jobId, "failed", Truncate(ex.Message), ct);
        }
    }

    /// <summary>
    /// Code review round 1 (2): the claim queued -> running only while the job is still queued; a cancel that changed the row first (its
    /// row version) makes the claim lose quietly, so the job does nothing and records no failure.
    /// </summary>
    private Task<bool> ClaimAsync(Guid org, Guid jobId, CancellationToken ct) =>
        uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.Id == jobId, ct);
            if (job.Status != "queued") return false;
            job.Status = "running";
            job.StartedAt = clock.UtcNow;
            job.Attempts++;
            job.FailureDetail = null;
            try
            {
                await db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }, ct);

    private Task SetStatusAsync(Guid org, Guid jobId, string status, string? detail, CancellationToken ct) =>
        uow.RunAsync(org, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var job = await db.Set<BackgroundJobRecord>().SingleAsync(j => j.Id == jobId, ct);
            job.Status = status;
            if (status == "running") { job.StartedAt = clock.UtcNow; job.Attempts++; }
            else job.FinishedAt = clock.UtcNow;
            job.FailureDetail = detail;
            await db.SaveChangesAsync(ct);
            return 0;
        }, ct);

    private static void SystemJob(IServiceProvider sp, string kind)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.SystemJob;
        actor.ActorName = $"{SystemActor.Name} ({kind})";
        actor.Source = "job";
    }

    private static string Truncate(string s) => s.Length <= 2000 ? s : s[..2000];
}
