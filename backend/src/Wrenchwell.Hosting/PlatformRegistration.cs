using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Exports;
using Wrenchwell.Modules.Exports.Contracts;
using Wrenchwell.Modules.Identity;
using Wrenchwell.Modules.Identity.Contracts;
using Wrenchwell.Modules.Platform;
using Wrenchwell.Modules.Platform.Contracts;
using Wrenchwell.Modules.Retention;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Hosting;

/// <summary>Operator console registrations (round R3, PLT-43/44/46/47). Called once from <see cref="WrenchwellServices.AddWrenchwell"/>.</summary>
public static class PlatformRegistration
{
    public static void AddPlatform(this IServiceCollection services, IConfiguration cfg)
    {
        services.Configure<OperatorOptions>(cfg.GetSection(OperatorOptions.Section));
        services.AddSingleton<IOneTimeCodes, OneTimeCodes>();
        services.AddScoped<OperatorContext>();
        services.AddScoped<OperatorAuthService>();
        services.AddScoped<OperatorAccountService>();
        services.AddScoped<TemplateService>();
        services.AddScoped<TenantRegistryService>();
        services.AddScoped<OpsRegisterService>();
        services.AddScoped<SandboxService>(); // Run 6 R4a (PLT-32): operator-created sandbox organizations (platform schema only)
        services.AddScoped<ITenantSideEffects, TenantSideEffects>();
    }
}

/// <summary>
/// Tenant-side effects of operator actions (PDM Decision 2). Runs SYNCHRONOUSLY in the calling host, after the platform
/// row has committed, through <see cref="IUnitOfWork"/>: the application role (ww_app), one transaction per step, with
/// app.org_id set to that organization. Chosen over a provisioning job because the operator needs the first
/// administrator's one-time link in the same response (D27) and the Worker skips organizations that are not active
/// (provisioning, offboarding). The actor is the reserved system actor with actor kind "operator" and the operator's
/// request id, so the organization's audit trail and the platform action log correlate by request id while foreign
/// keys that require an organization user (invited_by, requested_by, executed_by) stay valid.
/// Every method returns numbers, statuses and references only, never business content.
/// </summary>
public sealed class TenantSideEffects(IUnitOfWork uow, IClock clock, OrganizationJobs jobs) : ITenantSideEffects
{
    public Task<TenantProvisionOutcome> ProvisionAsync(Guid orgId, string organizationName, string firstAdminEmail, string firstAdminName, TemplateContent template,
        OperatorActor by, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            Act(sp, by);
            var db = sp.GetRequiredService<AppDbContext>();
            var provisioning = sp.GetRequiredService<ITenantProvisioning>();
            var audit = sp.GetRequiredService<IAuditWriter>();
            var display = template.Config.TryGetValue("licensee_display_name", out var d) && d is string s ? s : organizationName;
            await provisioning.EnsureTenantBaselineAsync(display, ct);

            // template configuration (known keys only; validated by the template service)
            var cfg = await db.Set<TenantConfiguration>().SingleAsync(ct);
            var before = new { cfg.LicenseeDisplayName, cfg.MailSenderName, cfg.MailSenderAddress, cfg.DiagnosticsOptIn };
            if (template.Config.TryGetValue("mail_sender_name", out var msn) && msn is string senderName) cfg.MailSenderName = senderName;
            if (template.Config.TryGetValue("mail_sender_address", out var msa) && msa is string senderAddress) cfg.MailSenderAddress = senderAddress;
            if (template.Config.TryGetValue("diagnostics_opt_in", out var dio) && dio is bool optIn) cfg.DiagnosticsOptIn = optIn;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("configuration.template_applied", "tenant_configuration", cfg.Id, before,
                new { template = template.TemplateName, version = template.TemplateVersion, cfg.LicenseeDisplayName, cfg.MailSenderName, cfg.MailSenderAddress, cfg.DiagnosticsOptIn }), ct);

            // pack switches from the template (platform.pack is readable by ww_app)
            var packs = await db.Set<Pack>().ToDictionaryAsync(p => p.Code, p => p.Id, ct);
            foreach (var (code, state) in template.PackSwitches)
            {
                var packId = packs[code];
                if (await db.Set<PackSwitch>().AnyAsync(p => p.PackId == packId && p.Scope == "organization" && p.EffectiveTo == null, ct)) continue;
                var sw = new PackSwitch
                {
                    Id = Ids.New(), PackId = packId, Scope = "organization", State = state, EffectiveFrom = clock.UtcNow,
                    ChangeReason = $"Provisioned from template {template.TemplateName} v{template.TemplateVersion}",
                };
                db.Add(sw);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry("pack_switch.set", "pack_switch", sw.Id, null, new { pack = code, state, scope = "organization" }), ct);
            }

            // first administrator invitation (D27: the one-time accept path is returned once; email may not be configured)
            var email = firstAdminEmail.Trim();
            var lowered = email.ToLowerInvariant();
            if (await db.Set<AppUser>().AnyAsync(u => u.EmailNormalized == lowered && u.Status != "deactivated", ct))
            {
                return new TenantProvisionOutcome(null, null, InvitationAlreadyIssued: true);
            }

            var roleId = await provisioning.RoleIdAsync(BaselineRoles.Administrator, ct);
            var invited = await sp.GetRequiredService<UserService>().InviteAsync(
                new InviteUserRequest(firstAdminName, email, null, roleId, true, null, $"First administrator (template {template.TemplateName} v{template.TemplateVersion})", null), ct);
            await audit.WriteAsync(new AuditEntry("organization.provisioned", "organization", orgId, null,
                new { template = template.TemplateName, version = template.TemplateVersion, roles = template.Roles, packs = template.PackSwitches }), ct);
            return new TenantProvisionOutcome(invited.AcceptPath, invited.ExpiresAt, false);
        }, ct);

    public Task RecordLifecycleAsync(Guid orgId, string action, string? reason, bool endSessions, OperatorActor by, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            Act(sp, by);
            var db = sp.GetRequiredService<AppDbContext>();
            var ended = 0;
            if (endSessions)
            {
                foreach (var s in await db.Set<Session>().Where(s => s.EndedAt == null).ToListAsync(ct))
                {
                    s.EndedAt = clock.UtcNow;
                    s.EndedReason = "revoked";
                    ended++;
                }

                await db.SaveChangesAsync(ct);
            }

            await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(action, "organization", orgId, null, new { sessions_ended = ended }, reason), ct);
            return 0;
        }, ct);

    public Task RefreshUsageAsync(Guid orgId, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var now = clock.UtcNow;
            var values = new Dictionary<string, long>
            {
                ["users"] = await db.Set<AppUser>().LongCountAsync(u => u.Id != SystemActor.Id && u.Status != "deactivated", ct),
                ["sites"] = await db.Set<Site>().LongCountAsync(ct),
                ["assets"] = await db.Set<Asset>().LongCountAsync(ct),
                ["file_bytes"] = await db.Set<FileObject>().Where(f => f.Status == "stored").SumAsync(f => (long?)f.SizeBytes, ct) ?? 0,
            };
            var existing = await db.Set<TenantUsageCounter>().ToListAsync(ct);
            foreach (var (metric, value) in values)
            {
                var row = existing.SingleOrDefault(c => c.Metric == metric);
                if (row is null) db.Add(new TenantUsageCounter { Id = Ids.New(), Metric = metric, MetricValue = value, MeasuredAt = now });
                else
                {
                    row.MetricValue = value;
                    row.MeasuredAt = now;
                }
            }

            await db.SaveChangesAsync(ct);
            return 0;
        }, ct);

    public async Task<TenantExportStatus> RequestExportAsync(Guid orgId, OperatorActor by, CancellationToken ct = default)
    {
        var manifestId = await uow.RunAsync(orgId, sp =>
        {
            Act(sp, by);
            return sp.GetRequiredService<ExportService>().RequestAsync(new ExportRequest(ExportKinds.TenantFull, null, null, null, null, ["electronic"], null), ct);
        }, ct);
        // the queued tenant_full job runs now, with the existing job runner (also for organizations the Worker skips)
        await jobs.RunQueuedAsync(orgId, ct);

        return await ExportStatusAsync(orgId, manifestId, ct) ?? throw new NotFoundException("Export");
    }

    public Task<TenantExportStatus?> ExportStatusAsync(Guid orgId, Guid manifestId, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var m = await db.Set<ExportManifest>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == manifestId && x.ExportKind == ExportKinds.TenantFull, ct);
            if (m is null) return null;
            var job = await db.Set<BackgroundJobRecord>().Where(j => j.RelatedId == m.Id).OrderByDescending(j => j.QueuedAt).Select(j => j.Status).FirstOrDefaultAsync(ct);
            return new TenantExportStatus(m.Id, job ?? (m.CompletedAt is null ? "queued" : "succeeded"), m.RequestedAt, m.CompletedAt, m.FileCount, m.DeliveredTo);
        }, ct);

    public Task<TenantExportStatus> RecordExportDeliveryAsync(Guid orgId, Guid manifestId, string deliveredTo, OperatorActor by, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            Act(sp, by);
            var db = sp.GetRequiredService<AppDbContext>();
            var m = await db.Set<ExportManifest>().SingleOrDefaultAsync(x => x.Id == manifestId && x.ExportKind == ExportKinds.TenantFull, ct) ?? throw new NotFoundException("Export");
            if (m.CompletedAt is null) throw new ConflictException("The export has not been produced yet.");
            var before = m.DeliveredTo;
            m.DeliveredTo = deliveredTo;
            await db.SaveChangesAsync(ct);
            await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry("export.delivered", "export_manifest", m.Id, new { delivered_to = before }, new { delivered_to = deliveredTo }), ct);
            return new TenantExportStatus(m.Id, "succeeded", m.RequestedAt, m.CompletedAt, m.FileCount, m.DeliveredTo);
        }, ct);

    public Task<IReadOnlyList<TenantPurgeOutcome>> PurgeAsync(Guid orgId, OperatorActor by, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            Act(sp, by);
            var db = sp.GetRequiredService<AppDbContext>();
            var retention = sp.GetRequiredService<RetentionService>();
            var approved = await db.Set<PurgePolicy>().Where(p => p.Status == "approved").OrderBy(p => p.CreatedAt).Select(p => p.Id).ToListAsync(ct);
            if (approved.Count == 0)
            {
                throw new ConflictException("This organization has no approved purge policy, so nothing can be purged. Choose keep, or the organization approves a purge policy (two people) first.");
            }

            var outcomes = new List<TenantPurgeOutcome>();
            foreach (var policyId in approved)
            {
                // the retention engine purges only eligible-kept records without a legal hold; it writes the purge record
                var r = await retention.ExecuteAsync(policyId, ct);
                outcomes.Add(new TenantPurgeOutcome(r.Id, r.RecordTypeName, r.RecordsPurged, r.RuleVersion, r.ManifestHash, r.ExecutedAt));
            }

            await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry("organization.offboarding_purge", "organization", orgId, null,
                new { purge_records = outcomes.Select(o => o.PurgeRecordId), records_purged = outcomes.Sum(o => o.RecordsPurged) }), ct);
            return (IReadOnlyList<TenantPurgeOutcome>)outcomes;
        }, ct);

    /// <summary>
    /// Run 6 R4a (PLT-32 rule 2): the synthetic seed of a sandbox, written as the system job through the product's own services (two sites;
    /// generated, never sampled: nothing is read from any other organization), then the creation or reset is audited in the sandbox's own
    /// chain as the operator. Idempotent: a site that exists already is not written again.
    /// </summary>
    public Task<SandboxSeedOutcome> SeedSandboxAsync(Guid orgId, string action, string? reason, Guid? replacesOrgId, OperatorActor by, CancellationToken ct = default) =>
        uow.RunAsync(orgId, async sp =>
        {
            var actor = sp.GetRequiredService<ActorContext>();
            actor.ActorId = SystemActor.Id;
            actor.ActorKind = ActorKind.SystemJob;
            actor.ActorName = $"{SystemActor.Name} (sandbox_seed)";
            actor.Source = "job";
            var db = sp.GetRequiredService<AppDbContext>();
            string zone;
            using (db.UnscopedRegistryRead())
            {
                zone = await db.Set<Organization>().Where(o => o.Id == orgId).Select(o => o.DefaultTimeZone).SingleAsync(ct);
            }

            var sites = sp.GetRequiredService<ISiteService>();
            var existing = (await sites.ListAsync(ct)).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var written = 0;
            foreach (var (name, code, city) in new[] { ("Sandbox North Plant", "SBXN", "Springfield"), ("Sandbox South Depot", "SBXS", "Riverton") })
            {
                if (existing.Contains(name)) continue;
                await sites.CreateAsync(new SiteInput(name, code, "1 Sample Road", null, city, "IL", null, "US", zone, null, null), ct);
                written++;
            }

            Act(sp, by);
            await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(action, "organization", orgId, null,
                new { org_kind = "sandbox", seed = "synthetic v1", sites = written, replaces_org_id = replacesOrgId }, reason), ct);
            return new SandboxSeedOutcome(written, 0);
        }, ct);

    private static void Act(IServiceProvider sp, OperatorActor by)
    {
        var actor = sp.GetRequiredService<ActorContext>();
        actor.ActorId = SystemActor.Id;
        actor.ActorKind = ActorKind.Operator;
        actor.ActorName = Truncate($"Platform operator {by.Name}", 200);
        actor.RequestId = by.RequestId;
        actor.SourceAddress = by.SourceAddress;
        actor.Source = "api";
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
