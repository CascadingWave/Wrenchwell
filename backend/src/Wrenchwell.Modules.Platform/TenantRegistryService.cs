using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Platform;

/// <summary>
/// The tenant registry seen by the operator (scr-plt-tenant-list/add/detail; PLT-43, PLT-44, PLT-46 hook, PLT-47).
/// Reads and writes only the platform schema through <see cref="PlatformDbContext"/> (ww_operator). Counts come from
/// platform.tenant_usage_counter only. Anything that must happen inside an organization (baseline, invitation, sessions,
/// export, purge) is delegated to <see cref="ITenantSideEffects"/>, which runs with the application role under that
/// organization's context AFTER the platform change has committed; it returns numbers, statuses and references only.
/// </summary>
public sealed class TenantRegistryService(
    PlatformDbContext db, IClock clock, OperatorContext op, ITenantSideEffects tenant, TemplateService templates, ILogger<TenantRegistryService> log)
{
    public static readonly string[] LimitKinds = ["requests_per_period", "file_storage_bytes", "concurrent_jobs", "import_rows"];

    // ------------------------------------------------------------------ reads

    public async Task<IReadOnlyList<TenantListItem>> ListAsync(string? search, string? status, CancellationToken ct = default)
    {
        op.Require();
        var q = db.Set<Organization>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim().ToLowerInvariant();
            q = q.Where(o => o.NameNormalized.Contains(s) || o.Code.Contains(s));
        }

        var orgs = await q.OrderBy(o => o.Name).Take(500).Select(o => new { o.Id, o.Name, o.Code, o.Status }).ToListAsync(ct);
        var ids = orgs.Select(o => o.Id).ToList();
        var counters = await db.Set<TenantUsageCounter>().AsNoTracking().Where(c => ids.Contains(c.OrgId)).ToListAsync(ct);
        return orgs.Select(o =>
        {
            var mine = counters.Where(c => c.OrgId == o.Id).ToList();
            long? Metric(string m) => mine.FirstOrDefault(c => c.Metric == m)?.MetricValue;
            return new TenantListItem(o.Id, o.Name, o.Code, o.Status, Metric("users"), Metric("sites"), Metric("file_bytes"), mine.Count == 0 ? null : mine.Min(c => c.MeasuredAt));
        }).ToList();
    }

    public async Task<TenantDetail> GetAsync(Guid id, CancellationToken ct = default)
    {
        op.Require();
        var o = await db.Set<Organization>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Tenant");
        var template = o.ProvisionedFromTemplateId is { } tid ? await db.Set<ProvisioningTemplate>().Where(t => t.Id == tid).Select(t => t.Name).SingleOrDefaultAsync(ct) : null;
        return new TenantDetail(o.Id, o.Name, o.Code, o.Status, o.DefaultTimeZone, o.DeploymentMode, template, o.ProvisionedTemplateVersion, o.CreatedAt, o.RowVersion,
            await OffboardingAsync(o, ct));
    }

    public async Task<TenantUsage> UsageAsync(Guid id, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        var counters = await db.Set<TenantUsageCounter>().AsNoTracking().Where(c => c.OrgId == id).OrderBy(c => c.Metric).ToListAsync(ct);
        return new TenantUsage(counters.Select(c => new UsageCounterView(c.Metric, c.MetricValue, c.MeasuredAt)).ToList());
    }

    /// <summary>Recounts through the tenant side (numbers only) and returns the counters.</summary>
    public async Task<TenantUsage> RefreshUsageAsync(Guid id, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        await tenant.RefreshUsageAsync(id, ct);
        db.ChangeTracker.Clear();
        return await UsageAsync(id, ct);
    }

    public async Task<IReadOnlyList<TenantLimitView>> LimitsAsync(Guid id, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var limits = await db.Set<TenantLimit>().AsNoTracking().Where(l => l.OrgId == id && l.EffectiveFrom <= today).ToListAsync(ct);
        var storage = await db.Set<TenantUsageCounter>().AsNoTracking().Where(c => c.OrgId == id && c.Metric == "file_bytes").Select(c => (long?)c.MetricValue).SingleOrDefaultAsync(ct);
        return LimitKinds.Select(kind =>
        {
            var l = limits.Where(x => x.LimitKind == kind).OrderByDescending(x => x.EffectiveFrom).FirstOrDefault();
            long? use = kind == "file_storage_bytes" ? storage : null;
            bool? breached = l is null || use is null ? null : use > l.LimitValue;
            return new TenantLimitView(kind, l?.LimitValue, l?.Unit, l?.WarningThreshold, l?.EffectiveFrom, use, breached, l?.RowVersion);
        }).ToList();
    }

    public async Task<IReadOnlyList<TenantLimitView>> SetLimitAsync(Guid id, SetTenantLimitRequest req, CancellationToken ct = default)
    {
        var org = await RequireOrgAsync(id, ct);
        RequireNotOffboarded(org);
        var errors = new Dictionary<string, string[]>();
        if (req.LimitKind is null || !LimitKinds.Contains(req.LimitKind)) errors["limitKind"] = ["Choose a limit."];
        if (req.LimitValue is not { } value || value < 0) errors["limitValue"] = ["Enter a value of zero or more."];
        var unit = req.Unit?.Trim();
        if (string.IsNullOrEmpty(unit) || unit.Length > 30) errors["unit"] = ["Enter the unit (up to 30 characters)."];
        if (req.WarningThreshold is { } w && (w < 0 || (req.LimitValue is { } lv && w > lv))) errors["warningThreshold"] = ["The warning threshold must be between zero and the limit."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var existing = await db.Set<TenantLimit>().SingleOrDefaultAsync(l => l.OrgId == id && l.LimitKind == req.LimitKind && l.EffectiveFrom == today, ct);
        object? before = null;
        if (existing is null)
        {
            db.Add(new TenantLimit { OrgId = id, Id = Ids.New(), LimitKind = req.LimitKind!, LimitValue = req.LimitValue!.Value, Unit = unit!, WarningThreshold = req.WarningThreshold, EffectiveFrom = today });
        }
        else
        {
            before = new { existing.LimitValue, existing.Unit, existing.WarningThreshold };
            existing.LimitValue = req.LimitValue!.Value;
            existing.Unit = unit!;
            existing.WarningThreshold = req.WarningThreshold;
        }

        PlatformStore.Log(db, clock, op, OperatorActions.LimitSet, id, "tenant_limit", null, new { kind = req.LimitKind, before, value = req.LimitValue, unit, warning = req.WarningThreshold });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await LimitsAsync(id, ct);
    }

    public async Task<IReadOnlyList<LifecycleEventView>> EventsAsync(Guid id, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        var rows = await (from e in db.Set<TenantLifecycleEvent>().AsNoTracking()
                          join o in db.Set<Operator>() on e.OperatorId equals o.Id
                          where e.OrgId == id
                          orderby e.OccurredAt descending
                          select new LifecycleEventView(e.Id, e.EventKind, e.OccurredAt, o.Name, e.Reason, e.ExportManifestId, e.PurgeRecordId)).ToListAsync(ct);
        return rows;
    }

    /// <summary>Support grants addressed to operators: read only (PLT-48 not built; default deny).</summary>
    public async Task<IReadOnlyList<SupportGrantView>> GrantsAsync(Guid id, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        var now = clock.UtcNow;
        return await (from g in db.Set<SupportGrant>().AsNoTracking()
                      join o in db.Set<Operator>() on g.OperatorId equals o.Id
                      where g.OrgId == id
                      orderby g.StartsAt descending
                      select new SupportGrantView(g.Id, o.Name, g.StartsAt, g.ExpiresAt, g.RevokedAt, g.Reason,
                          g.RevokedAt != null ? "revoked" : g.ExpiresAt <= now ? "expired" : g.StartsAt > now ? "scheduled" : "active")).ToListAsync(ct);
    }

    /// <summary>IANA zone names as the database knows them (the list the organization time-zone trigger validates against).</summary>
    public async Task<IReadOnlyList<string>> TimeZonesAsync(CancellationToken ct = default)
    {
        op.Require();
        var zones = await db.Database.SqlQuery<string>($"SELECT name AS \"Value\" FROM pg_timezone_names WHERE name LIKE '%/%' AND name NOT LIKE 'posix/%' AND name NOT LIKE 'Etc/%' ORDER BY name").ToListAsync(ct);
        return zones.Where(Wrenchwell.Modules.Tenancy.Contracts.SiteDateMath.IsKnownZone).ToList(); // Run 7 CO-R7-16: only zones the runtime resolves
    }

    // ------------------------------------------------------------------ provisioning (PLT-44)

    public async Task<ProvisionTenantResult> ProvisionAsync(ProvisionTenantRequest req, CancellationToken ct = default)
    {
        op.Require();
        var errors = new Dictionary<string, string[]>();
        var name = req.Name?.Trim() ?? string.Empty;
        var code = req.Code?.Trim().ToLowerInvariant() ?? string.Empty;
        var tz = req.DefaultTimeZone?.Trim() ?? string.Empty;
        var email = req.FirstAdminEmail?.Trim() ?? string.Empty;
        if (req.TemplateId is null) errors["templateId"] = ["Choose a template."];
        if (name.Length == 0) errors["name"] = ["Enter the organization name."];
        else if (name.Length > 200) errors["name"] = ["Use at most 200 characters."];
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$")) errors["code"] = ["Use 3 to 40 letters, digits or hyphens, starting and ending with a letter or digit."];
        if (tz.Length == 0) errors["defaultTimeZone"] = ["Choose a time zone."];
        else if (!await db.Database.SqlQuery<bool>($"SELECT EXISTS (SELECT 1 FROM pg_timezone_names WHERE name = {tz}) AS \"Value\"").SingleAsync(ct)) errors["defaultTimeZone"] = ["Choose a time zone from the list."];
        if (!IsEmail(email)) errors["firstAdminEmail"] = ["Enter a valid email address."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var template = await db.Set<ProvisioningTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == req.TemplateId, ct)
            ?? throw new ValidationException("templateId", "Choose a template.");
        if (!template.Active) throw new ValidationException("templateId", "This template version is not active. Choose the current version.");
        var content = await templates.ContentAsync(template, ct);
        // Run 6 R4a (PLT-32 rule 1): template kinds do not mix; a sandbox is created through the sandbox route only
        if (content.Kind == TemplateKinds.Sandbox) throw new CodedException(422, SandboxErrors.TemplateInvalid, "This is a sandbox template. Create a sandbox from it under Sandboxes.");

        // AC3 + AC5: a name or code used anywhere in the installation is refused (the unique keys are the backstop)
        var lowered = name.ToLowerInvariant();
        if (await db.Set<Organization>().AnyAsync(o => o.Code == code || o.NameNormalized == lowered, ct))
        {
            throw new ConflictException("That name or short code is already in use. Names and short codes must be unique across the installation.");
        }

        var org = new Organization
        {
            Id = Ids.New(), Code = code, Name = name, Status = TenantStatuses.Provisioning, ProvisionedFromTemplateId = template.Id,
            ProvisionedTemplateVersion = template.Version, DeploymentMode = "hosted", DefaultTimeZone = tz,
        };
        db.Add(org);
        db.Add(new TenantLifecycleEvent
        {
            OrgId = org.Id, Id = Ids.New(), EventKind = "created", OccurredAt = clock.UtcNow, OperatorId = op.OperatorId,
            Reason = Truncate($"Provisioned from {template.Name} v{template.Version}", 1000),
        });
        PlatformStore.Log(db, clock, op, OperatorActions.TenantProvisioned, org.Id, "organization", org.Id, new { template = template.Name, template_version = template.Version, code });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await CompleteProvisioningAsync(org.Id, email, content, ct);
    }

    /// <summary>Re-runs the tenant side of a provisioning that stopped part-way (status still provisioning). Idempotent.</summary>
    public async Task<ProvisionTenantResult> ResumeProvisioningAsync(Guid id, string? firstAdminEmail, CancellationToken ct = default)
    {
        var org = await RequireOrgAsync(id, ct);
        if (org.Status != TenantStatuses.Provisioning) throw new ConflictException("Only an organization still provisioning can be resumed.");
        var email = firstAdminEmail?.Trim() ?? string.Empty;
        if (!IsEmail(email)) throw new ValidationException("firstAdminEmail", "Enter a valid email address.");
        var template = await db.Set<ProvisioningTemplate>().AsNoTracking().SingleAsync(t => t.Id == org.ProvisionedFromTemplateId, ct);
        return await CompleteProvisioningAsync(id, email, await templates.ContentAsync(template, ct), ct);
    }

    private async Task<ProvisionTenantResult> CompleteProvisioningAsync(Guid orgId, string email, TemplateContent content, CancellationToken ct)
    {
        var name = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.Name).SingleAsync(ct);
        var outcome = await tenant.ProvisionAsync(orgId, name, email, "First administrator", content, op.Actor, ct);
        await tenant.RefreshUsageAsync(orgId, ct);

        db.ChangeTracker.Clear();
        var org = await db.Set<Organization>().SingleAsync(o => o.Id == orgId, ct);
        org.Status = TenantStatuses.Active;
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return new ProvisionTenantResult(orgId, org.Status, outcome.FirstAdminAcceptPath, outcome.FirstAdminInvitationExpiresAt);
    }

    // ------------------------------------------------------------------ lifecycle (PLT-43 AC1/AC2)

    public async Task<TenantDetail> SuspendAsync(Guid id, TenantActionRequest req, CancellationToken ct = default)
    {
        var reason = RequireReason(req.Reason);
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        if (org.Status != TenantStatuses.Active) throw new ConflictException("Only an active organization can be suspended.");
        org.Status = TenantStatuses.Suspended;
        AddEvent(org.Id, "suspended", reason);
        PlatformStore.Log(db, clock, op, OperatorActions.TenantSuspended, org.Id, "organization", org.Id, new { reason });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        // sessions end now (they would also be refused on their next request because the status is not active)
        await SideEffectAsync(() => tenant.RecordLifecycleAsync(id, "organization.suspended", reason, endSessions: true, op.Actor, ct), id, "suspend");
        return await GetAsync(id, ct);
    }

    public async Task<TenantDetail> ReactivateAsync(Guid id, TenantActionRequest req, CancellationToken ct = default)
    {
        var reason = RequireReason(req.Reason);
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        if (org.Status != TenantStatuses.Suspended) throw new ConflictException("Only a suspended organization can be reactivated.");
        org.Status = TenantStatuses.Active;
        AddEvent(org.Id, "reactivated", reason);
        PlatformStore.Log(db, clock, op, OperatorActions.TenantReactivated, org.Id, "organization", org.Id, new { reason });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        await SideEffectAsync(() => tenant.RecordLifecycleAsync(id, "organization.reactivated", reason, endSessions: false, op.Actor, ct), id, "reactivate");
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ export and offboarding (PLT-46 hook, PLT-47)

    public async Task<TenantDetail> StartOffboardingAsync(Guid id, TenantActionRequest req, CancellationToken ct = default)
    {
        var reason = RequireReason(req.Reason);
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        if (org.Status is not (TenantStatuses.Active or TenantStatuses.Suspended)) throw new ConflictException("Offboarding starts from an active or suspended organization.");
        org.Status = TenantStatuses.Offboarding;
        AddEvent(org.Id, TenantLifecycleKinds.OffboardStarted, reason);
        PlatformStore.Log(db, clock, op, OperatorActions.OffboardingStarted, org.Id, "organization", org.Id, new { reason });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        await SideEffectAsync(() => tenant.RecordLifecycleAsync(id, "organization.offboarding_started", reason, endSessions: true, op.Actor, ct), id, "offboard");
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// The operator REQUESTS the complete organization export; the application role produces it under the organization's
    /// context (ExportService tenant_full). The console receives the manifest reference and status, never the contents.
    /// </summary>
    public async Task<TenantExportStatus> RequestExportAsync(Guid id, CancellationToken ct = default)
    {
        var org = await RequireOrgAsync(id, ct);
        if (org.Status is TenantStatuses.Provisioning or TenantStatuses.Offboarded) throw new ConflictException("An export is not available for an organization in this status.");
        var status = await tenant.RequestExportAsync(id, op.Actor, ct);
        PlatformStore.Log(db, clock, op, OperatorActions.ExportRequested, id, "export_manifest", status.ManifestId, new { job = status.JobStatus });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return status;
    }

    public async Task<TenantExportStatus> ExportStatusAsync(Guid id, Guid manifestId, CancellationToken ct = default)
    {
        await RequireOrgAsync(id, ct);
        await RequireRequestedHereAsync(id, manifestId, ct);
        return await tenant.ExportStatusAsync(id, manifestId, ct) ?? throw new NotFoundException("Export");
    }

    /// <summary>Records the delivery of a completed export: delivered_to on the manifest (tenant side) and an export_delivered ledger event.</summary>
    public async Task<TenantDetail> RecordExportDeliveryAsync(Guid id, RecordExportDeliveryRequest req, CancellationToken ct = default)
    {
        var deliveredTo = req.DeliveredTo?.Trim() ?? string.Empty;
        if (deliveredTo.Length is 0 or > 300) throw new ValidationException("deliveredTo", "Say to whom and how the export was delivered (up to 300 characters).");
        if (req.ExportManifestId is not { } manifestId) throw new ValidationException("exportManifestId", "Request the tenant export first.");
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        if (org.Status != TenantStatuses.Offboarding) throw new ConflictException("Export delivery is recorded while the organization is offboarding.");
        await RequireRequestedHereAsync(id, manifestId, ct);
        var status = await tenant.ExportStatusAsync(id, manifestId, ct) ?? throw new NotFoundException("Export");
        if (status.CompletedAt is null || status.JobStatus != "succeeded") throw new ConflictException("The export has not been produced yet. Wait until it has completed.");

        await tenant.RecordExportDeliveryAsync(id, manifestId, deliveredTo, op.Actor, ct);
        db.ChangeTracker.Clear();
        // the organization row is not changed; the ledger holds the event (the delivery target stays on the tenant's manifest)
        AddEvent(id, "export_delivered", null, exportManifestId: manifestId);
        PlatformStore.Log(db, clock, op, OperatorActions.ExportDelivered, id, "export_manifest", manifestId);
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// PLT-47: keep or purge, only after the export was produced AND its delivery recorded (AC1). Keep is the default and
    /// changes nothing (AC3). Purge runs the organization's approved purge policies through the retention engine under the
    /// organization's context: records under legal hold or inside retention are refused (AC2); each purge record is
    /// referenced from the platform ledger without business content (AC4).
    /// </summary>
    public async Task<KeepOrPurgeResult> ChooseKeepOrPurgeAsync(Guid id, KeepOrPurgeRequest req, CancellationToken ct = default)
    {
        if (req.Decision is not ("keep" or "purge")) throw new ValidationException("decision", "Choose keep or purge.");
        var reason = RequireReason(req.Reason);
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        var state = await OffboardingAsync(org, ct);
        if (org.Status != TenantStatuses.Offboarding || state is null) throw new ConflictException("Keep or purge is chosen while the organization is offboarding.");
        if (state.ExportDeliveredAt is null) throw new ConflictException("The tenant export must be produced and its delivery recorded before keep or purge can be chosen.");
        if (state.Decision is not null) throw new ConflictException($"The decision was already recorded ({state.Decision}).");

        if (req.Decision == "keep")
        {
            PlatformStore.Log(db, clock, op, OperatorActions.OffboardingKeep, id, "organization", id, new { reason });
            await PlatformStore.SaveAsync(db, op.OperatorId, ct);
            await SideEffectAsync(() => tenant.RecordLifecycleAsync(id, "organization.offboarding_keep", reason, endSessions: false, op.Actor, ct), id, "keep");
            return new KeepOrPurgeResult("keep", []);
        }

        var purges = await tenant.PurgeAsync(id, op.Actor, ct);
        db.ChangeTracker.Clear();
        foreach (var p in purges) AddEvent(id, "purged", reason, purgeRecordId: p.PurgeRecordId);
        PlatformStore.Log(db, clock, op, OperatorActions.OffboardingPurge, id, "organization", id, new
        {
            reason, purge_records = purges.Select(p => new { purge_record_id = p.PurgeRecordId, record_type = p.RecordType, records_purged = p.RecordsPurged, rule_version = p.RuleVersion, manifest_hash = p.ManifestHash }),
        });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return new KeepOrPurgeResult("purge", purges);
    }

    public async Task<TenantDetail> MarkOffboardedAsync(Guid id, TenantActionRequest req, CancellationToken ct = default)
    {
        var reason = RequireReason(req.Reason);
        var org = await ForChangeAsync(id, req.RowVersion, ct);
        var state = await OffboardingAsync(org, ct);
        if (org.Status != TenantStatuses.Offboarding || state is null || !state.CanMarkOffboarded) throw new ConflictException("Record the export delivery and the keep-or-purge decision first.");
        org.Status = TenantStatuses.Offboarded;
        PlatformStore.Log(db, clock, op, OperatorActions.Offboarded, id, "organization", id, new { reason });
        await PlatformStore.SaveAsync(db, op.OperatorId, ct);
        return await GetAsync(id, ct);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<OffboardingState?> OffboardingAsync(Organization org, CancellationToken ct)
    {
        if (org.Status is not (TenantStatuses.Offboarding or TenantStatuses.Offboarded)) return null;
        var started = await db.Set<TenantLifecycleEvent>().AsNoTracking().Where(e => e.OrgId == org.Id && e.EventKind == TenantLifecycleKinds.OffboardStarted)
            .OrderByDescending(e => e.OccurredAt).Select(e => (DateTimeOffset?)e.OccurredAt).FirstOrDefaultAsync(ct);
        if (started is not { } since) return null;
        var delivered = await db.Set<TenantLifecycleEvent>().AsNoTracking().Where(e => e.OrgId == org.Id && e.EventKind == "export_delivered" && e.OccurredAt >= since)
            .OrderByDescending(e => e.OccurredAt).Select(e => new { e.OccurredAt, e.ExportManifestId }).FirstOrDefaultAsync(ct);
        var requested = await db.Set<OperatorActionLog>().AsNoTracking().Where(a => a.TargetOrgId == org.Id && a.Action == OperatorActions.ExportRequested && a.OccurredAt >= since)
            .OrderByDescending(a => a.OccurredAt).Select(a => a.EntityId).FirstOrDefaultAsync(ct);
        var decision = await db.Set<OperatorActionLog>().AsNoTracking()
            .Where(a => a.TargetOrgId == org.Id && (a.Action == OperatorActions.OffboardingKeep || a.Action == OperatorActions.OffboardingPurge) && a.OccurredAt >= since)
            .OrderByDescending(a => a.OccurredAt).Select(a => new { a.Action, a.OccurredAt }).FirstOrDefaultAsync(ct);
        var manifestId = delivered?.ExportManifestId ?? requested;
        TenantExportStatus? export = null;
        if (manifestId is { } mid)
        {
            try
            {
                export = await tenant.ExportStatusAsync(org.Id, mid, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Export status unavailable for organization {OrgId}", org.Id);
            }
        }

        var decided = decision?.Action switch { OperatorActions.OffboardingKeep => "keep", OperatorActions.OffboardingPurge => "purge", _ => null };
        return new OffboardingState(since, manifestId, export?.JobStatus, export?.CompletedAt, delivered?.OccurredAt, decided, decision?.OccurredAt,
            org.Status == TenantStatuses.Offboarding && delivered is not null && decided is null,
            org.Status == TenantStatuses.Offboarding && delivered is not null && decided is not null);
    }

    private async Task RequireRequestedHereAsync(Guid orgId, Guid manifestId, CancellationToken ct)
    {
        if (!await db.Set<OperatorActionLog>().AnyAsync(a => a.TargetOrgId == orgId && a.Action == OperatorActions.ExportRequested && a.EntityId == manifestId, ct))
        {
            throw new NotFoundException("Export");
        }
    }

    private void AddEvent(Guid orgId, string kind, string? reason, Guid? exportManifestId = null, Guid? purgeRecordId = null) =>
        db.Add(new TenantLifecycleEvent
        {
            OrgId = orgId, Id = Ids.New(), EventKind = kind, OccurredAt = clock.UtcNow, OperatorId = op.OperatorId, Reason = reason,
            ExportManifestId = exportManifestId, PurgeRecordId = purgeRecordId,
        });

    private async Task<Organization> RequireOrgAsync(Guid id, CancellationToken ct)
    {
        op.Require();
        return await db.Set<Organization>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Tenant");
    }

    private async Task<Organization> ForChangeAsync(Guid id, int? rowVersion, CancellationToken ct)
    {
        op.Require();
        var org = await db.Set<Organization>().SingleOrDefaultAsync(o => o.Id == id, ct) ?? throw new NotFoundException("Tenant");
        if (rowVersion is null || rowVersion != org.RowVersion) throw new ConcurrencyException();
        RequireNotOffboarded(org);
        return org;
    }

    private static void RequireNotOffboarded(Organization org)
    {
        if (org.Status == TenantStatuses.Offboarded) throw new ConflictException("Offboarded tenants are read only. Only the lifecycle ledger remains.");
    }

    private static string RequireReason(string? reason)
    {
        var r = reason?.Trim() ?? string.Empty;
        if (r.Length == 0) throw new ValidationException("reason", "Give a reason.");
        if (r.Length > 1000) throw new ValidationException("reason", "Use at most 1000 characters.");
        return r;
    }

    /// <summary>The platform change has committed; a failing tenant-side effect is logged (the status already governs access).</summary>
    private async Task SideEffectAsync(Func<Task> work, Guid orgId, string what)
    {
        try
        {
            await work();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Tenant-side effect '{What}' failed for organization {OrgId}; the platform status change stands", what, orgId);
        }
    }

    private static bool IsEmail(string email)
    {
        if (email.Length is 0 or > 320 || !email.Contains('@')) return false;
        return MailAddress.TryCreate(email, out var a) && a.Address == email;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];

    internal static string Json(object o) => JsonSerializer.Serialize(o);
}
