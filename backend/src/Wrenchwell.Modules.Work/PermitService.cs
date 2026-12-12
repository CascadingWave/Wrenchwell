using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;

namespace Wrenchwell.Modules.Work;

/// <summary>The input of the one permit create core (S17, F525): the subject route and the work-order route both build it.</summary>
internal sealed record PermitCreateInput(Guid? Id, Guid? PermitTemplateVersionId, Guid? PermitTemplateId, string? TemplateGroup, string? SubjectKind, Guid? SubjectId,
    string? PermitNumber, JsonObject? FieldValues, int? RequestedDurationMinutes);

/// <summary>
/// Run 9 R5 permit engine (PEN-34; D15; K532, K533, K545; contract R5Support T3 and T5). A permit is read and changed by its site: the site of
/// its work order, or the site of its subject (an asset or a location node) for a permit without a work order. Outside the caller's sites,
/// another organization's and an unknown id answer the same 404. Signer slots are signed through the R3 record signature path
/// (<see cref="IPermitSignaturePort"/>): in slot order, one signature per slot (the permit row is locked, the unique index is the backstop), one
/// person per permit (separation of duties, D11); the last required slot activates the permit for the version's maximum duration. A cancel
/// before the minimum wait is refused (block) or recorded as an early close with its reason. Links make a permit count for a work order's
/// gate and view while open; ended, never deleted. Every change is audited in the request's transaction.
/// </summary>
/// <remarks>
/// Run 12 R2 (SAF-01, SAF-47, SAF-48, SAF-50, SAF-51; Addendum S17 b to j, S27, S34, S37; forks F502, F503, F525, F526, F527, F669): the ONE permit
/// core. Create (also behind POST /work-orders/{id}/permits) saves a draft with empty required fields, takes the planner's duration
/// (duration_set) and a selector group resolved by the subject's pack flag (mode_selected); signing checks every required field (422
/// permit_field_required naming each), the slot's role (a role template instance at the site, F669) and the named signer; post-sign values are
/// append-only entries (field_entered; the anchor field write-once, work_ended, one minimum-wait clock); cancel (also behind PUT
/// /work-orders/{id}/permits/{permitId}) checks the authority (the version's cancel role, or permits.administer with an override reason),
/// the at-cancel fields, the minimum wait from the anchor when the condition holds and a decision per open depends_on child, then writes the
/// entries before the status change, the children, the parent and the retention stamp (F527) in one transaction; an expired permit is
/// cancelled too, also on a closed order (S37). A non-person issue, sign, entry or cancel is refused 403 regulated_action_person_only with one
/// records.regulatedaction.refused row (F502).
/// </remarks>
public sealed class PermitService(AppDbContext db, IAuditWriter audit, WorkAccess access, IActorContext actor, IClock clock, RuleLookup rules,
    IPermitSignaturePort signatures, ILogger<PermitService> log, Wrenchwell.Modules.Config.Contracts.IPackActivityGuard packGuard,
    Wrenchwell.Modules.Identity.Contracts.IQualificationGate qualifications, IRefusalAudit refusals,
    Wrenchwell.Modules.Labels.Contracts.ICodeRenderer codes)
{
    public const string Entity = "Permit";
    public const string SubjectEntity = "Permit subject";
    public const string StatusRuleSet = "platform.offline_status";
    public const string StalenessKey = "permit_status_staleness_minutes";
    private const int DefaultStalenessMinutes = 60; // the seeded default of platform.offline_status (PD4), used only when the rule cannot be read
    private const int ReasonMax = 500;
    private const int NumberMax = 100;
    private const int TesterLabelMax = 40;
    private const int Conflict = 409;
    private const int Unprocessable = 422;
    private const int Forbidden = 403;
    private const int NotFoundStatus = 404;
    private const string VersionEntity = "Permit template version";

    private bool IsPerson => actor.ActorKind == ActorKind.User;

    private Guid Me => IsPerson ? actor.ActorId : SystemActor.Id;

    private DateTimeOffset? dbNow;

    /// <summary>Run 9 Gate 4 H4 (K749): the ONE database-clock instant of this request for every permit timing decision (never the host clock).</summary>
    private async Task<DateTimeOffset> NowAsync(CancellationToken ct) => dbNow ??= await DbClock.NowAsync(db, ct);

    // ------------------------------------------------------------------------------------------------ the person-only guard (F502, F522)

    /// <summary>
    /// F502 / S27: issue, sign, entry and cancel are a person's: anything else is refused 403 regulated_action_person_only with ONE
    /// records.regulatedaction.refused row written in its own unit (IRefusalAudit), before anything is looked up or changed.
    /// </summary>
    internal async Task RegulatedActorGuardAsync(Guid? permitId, string action, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, SignatureEntityTypes.Permit, permitId ?? Guid.Empty, null,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action, subject_kind = RegulatedSubjects.Permit, permit_id = permitId, reason = "human_only",
                code = RegulatedActorGuard.Code,
            }), ct);
        RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
    }

    // ------------------------------------------------------------------------------------------------ create (D15; S17 b h j)

    /// <summary>POST /permits: a permit on an asset or a location node without a work order (D15).</summary>
    public async Task<PermitDetailView> CreateAsync(CreateSubjectPermit req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await RegulatedActorGuardAsync(req.Id, "issue", ct);
        var (p, _, _, site) = await CreateCoreAsync(new PermitCreateInput(req.Id, req.PermitTemplateVersionId, null, req.TemplateGroup, req.SubjectKind, req.SubjectId,
            req.PermitNumber, req.FieldValues, req.RequestedDurationMinutes), null, ct);
        return await DetailAsync(p, site, ct);
    }

    /// <summary>
    /// The ONE create core (F525). Site and rights first (an id outside the caller's sites, of another organization or unknown answers 404 before
    /// any content check), the version (explicit, or the selector group resolved by the subject's pack flag), the pack in force at the site,
    /// then the content: number, the planner's duration (1 to the version maximum; required when the version says so), the field values (a draft
    /// may leave required fields empty; checked at signing) and the person fields (the role at the site).
    /// </summary>
    internal async Task<(WorkOrderPermit Permit, PermitTemplate Template, PermitTemplateVersion Version, Guid Site)> CreateCoreAsync(PermitCreateInput req, WorkOrder? w,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        string? kind = null;
        Guid site;
        if (w is null)
        {
            kind = WorkOrderService.Clean(req.SubjectKind);
            if (kind is not (R5Values.SubjectAsset or R5Values.SubjectLocation)) errors["subjectKind"] = ["Choose asset or location_node."];
            if (req.SubjectId is null) errors["subjectId"] = ["Say what the permit is for."];
            if (errors.Count > 0) throw new ValidationException(errors);
            site = await SubjectSiteAsync(kind!, req.SubjectId!.Value, ct);
            await EnsureRightsAsync(site, ct);
        }
        else
        {
            site = w.SiteId;
        }

        var (template, version, flagState) = await ResolveVersionAsync(req, w, kind, site, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);
        // Run 9 R7 (PEN-52-AC7): a permit of a pack template waits for a concurrent switch-off (FOR SHARE) and needs the pack in force at the site
        if (template.PackId is { } packId)
        {
            // spec R2 "Pack gate" (SAF-01 AC5): a version of a pack family that is not on at the permit's site answers the unknown-id 404; a
            // concurrent switch-off is still decided by the guard below (FOR SHARE, 409 pack_not_active, PEN-52-AC7)
            if (!await PackOnAtSiteAsync(packId, site, ct)) throw new NotFoundException(VersionEntity);
            await packGuard.EnsureActiveAsync(packId, site, ct);
        }

        var number = WorkOrderService.Clean(req.PermitNumber);
        if (template.RequiresNumber && number is null) errors["permitNumber"] = ["Enter the permit number."];
        if (number is { Length: > NumberMax }) errors["permitNumber"] = [$"Keep the permit number to {NumberMax} characters."];
        if (req.Id is { } clientId && !Ids.IsVersion7(clientId)) errors["id"] = ["The id must be a UUIDv7."];
        CheckDuration(req.RequestedDurationMinutes, version, errors);
        var values = PermitRules.FieldValues(version, req.FieldValues, errors, draft: PermitRules.ActivatesAtSigning(version));
        if (errors.Count > 0) throw new ValidationException(errors);
        await PersonFieldsAsync(version, values, site, ct);

        var now = await NowAsync(ct);
        var p = new WorkOrderPermit
        {
            Id = req.Id ?? Ids.New(), WorkOrderId = w?.Id, SubjectKind = w is null ? kind : null, SubjectId = w is null ? req.SubjectId : null, SiteId = site,
            PermitTemplateId = template.Id, PermitNumber = number, EnteredBy = Me, FieldValues = values,
        };
        if (req.RequestedDurationMinutes is { } minutes)
        {
            // S17h: the planner's duration, its setter and the database clock of the setting (the three together, ck_work_order_permit_duration_set)
            p.RequestedDurationMinutes = minutes;
            p.DurationSetBy = Me;
            p.DurationSetAt = now;
        }

        PermitRules.Start(p, version, now); // K742 (G1): issued_at and the expiry from it carry the database clock
        db.Add(p);
        await SaveMappedAsync(ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.PermitAdded, SignatureEntityTypes.Permit, p.Id, null,
            new
            {
                work_order_id = w?.Id, number = w?.Number, subject_kind = p.SubjectKind, subject_id = p.SubjectId, permit_template_id = template.Id, permit_name = template.Name,
                legally_required = version.HardStop ?? template.LegallyRequired, permit_template_version_id = version.Id, version_no = version.VersionNo, permit_number = number,
                status = p.Status, issued_at = p.IssuedAt, expires_at = p.ExpiresAt, requested_duration_minutes = p.RequestedDurationMinutes,
            }, SiteId: site), ct);
        if (p.RequestedDurationMinutes is not null)
        {
            await audit.WriteAsync(new AuditEntry(PermitR12Events.DurationSet, SignatureEntityTypes.Permit, p.Id, null,
                new { permit_id = p.Id, requested_duration_minutes = p.RequestedDurationMinutes, max_duration_minutes = version.MaxDurationMinutes, duration_set_at = p.DurationSetAt, permit_number = number },
                SiteId: site), ct);
        }

        if (template.SelectorGroup is not null)
        {
            // S17j / SAF-50 AC1: the template the subject's flag picked, with the flag state at creation
            await audit.WriteAsync(new AuditEntry(PermitR12Events.ModeSelected, SignatureEntityTypes.Permit, p.Id, null,
                new
                {
                    permit_id = p.Id, selector_group = template.SelectorGroup, flag_code = template.SelectorFlagCode, flag_set = flagState, template_code = template.PackTemplateCode,
                    permit_template_id = template.Id, permit_template_version_id = version.Id, hard_stop = version.HardStop ?? template.LegallyRequired,
                }, SiteId: site), ct);
        }

        log.LogInformation("Permit {PermitId} ({Status}) added (work order {WorkOrderId}, subject {SubjectKind} {SubjectId})", p.Id, p.Status, w?.Id, kind, req.SubjectId);
        return (p, template, version, site);
    }

    /// <summary>
    /// The version a new permit takes: an explicit published version (an unknown id or another organization's answers 404; a version that takes
    /// effect later 422; a version of a selector template the subject's flag does not pick 422 permit_mode_selected_by_asset), or the template of
    /// the selector group the flag picks and its version in force on the site's day.
    /// </summary>
    private async Task<(PermitTemplate Template, PermitTemplateVersion Version, bool? FlagState)> ResolveVersionAsync(PermitCreateInput req, WorkOrder? w, string? kind,
        Guid site, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct); // business date (F557, F735): the version in force on the site-local day of IClock
        if (req.PermitTemplateVersionId is { } vid)
        {
            if (!await db.Set<PermitTemplateVersion>().AsNoTracking().AnyAsync(x => x.Id == vid, ct)) throw new NotFoundException(VersionEntity);
            var (t, v) = await PermitRules.PublishedAsync(db, vid, req.PermitTemplateId, errors, ct);
            if (errors.Count > 0) return (t, v, null);
            if (v.EffectiveFrom is { } from && from > today)
                errors["permitTemplateVersionId"] = [$"This version takes effect on {from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}."];
            bool? flag = null;
            if (t.SelectorGroup is not null && t.SelectorFlagCode is { } code)
            {
                flag = await FlagSetAsync(code, w, kind, req.SubjectId, ct);
                if (t.SelectorWhenFlag != flag)
                {
                    throw new CodedException(Unprocessable, PermitR12Codes.ModeByAsset,
                        "The asset's flag decides which of these permits applies; create the permit from its group or choose the other one.",
                        new Dictionary<string, object?> { ["field"] = "permitTemplateVersionId", ["templateGroup"] = t.SelectorGroup, ["flagSet"] = flag });
                }
            }

            return (t, v, flag);
        }

        var group = WorkOrderService.Clean(req.TemplateGroup);
        if (group is null)
        {
            errors["permitTemplateVersionId"] = ["Choose the permit version."];
            return (null!, null!, null);
        }

        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => t.SelectorGroup == group && t.Active && t.RetiredAt == null).ToListAsync(ct);
        if (templates.Count == 0 || templates.Select(t => t.SelectorFlagCode).Distinct().Count() != 1)
        {
            errors["templateGroup"] = ["Choose a permit group of this organization."];
            return (null!, null!, null);
        }

        var state = await FlagSetAsync(templates[0].SelectorFlagCode!, w, kind, req.SubjectId, ct);
        var picked = PermitR12Rules.SelectByFlag([.. templates.Select(t => new PermitSelectorFact(t.Id, t.SelectorWhenFlag == true))], state);
        var template = templates.FirstOrDefault(t => t.Id == picked);
        if (template is null)
        {
            errors["templateGroup"] = ["No permit of this group applies to this asset."];
            return (null!, null!, null);
        }

        var published = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => v.PermitTemplateId == template.Id && v.State == R5Values.VersionPublished).ToListAsync(ct);
        var inForce = PermitR12Rules.InForce([.. published.Select(v => new PermitVersionFact(v.Id, v.VersionNo, v.EffectiveFrom))], today);
        var version = published.FirstOrDefault(v => v.Id == inForce);
        if (version is null)
        {
            errors["templateGroup"] = [$"{template.Name} has no version in force today."];
            return (null!, null!, null);
        }

        return (template, version, state);
    }

    /// <summary>S17j: the pack flag is set on the subject asset (or, on the work-order path, on an asset of the order); a location has no flag.</summary>
    private async Task<bool> FlagSetAsync(string flagCode, WorkOrder? w, string? kind, Guid? subjectId, CancellationToken ct)
    {
        List<Guid> assets = w is not null
            ? await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => a.WorkOrderId == w.Id).Select(a => a.AssetId).ToListAsync(ct)
            : kind == R5Values.SubjectAsset && subjectId is { } s ? [s] : [];
        if (assets.Count == 0) return false;
        return await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                      join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                      where d.Code == flagCode && f.ClearedAt == null && assets.Contains(f.AssetId)
                      select f.Id).AnyAsync(ct);
    }

    /// <summary>The pack is on at the site as last committed (the site's own switch, else the organization's); no lock.</summary>
    private async Task<bool> PackOnAtSiteAsync(Guid packId, Guid site, CancellationToken ct)
    {
        if (await db.Set<Pack>().AsNoTracking().Where(x => x.Id == packId).Select(x => x.Code).SingleOrDefaultAsync(ct) == "core") return true; // the core pack is always on
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.PackId == packId && x.EffectiveTo == null && (x.SiteId == null || x.SiteId == site))
            .Select(x => new { x.SiteId, x.State }).ToListAsync(ct);
        var state = rows.FirstOrDefault(r => r.SiteId == site)?.State ?? rows.FirstOrDefault(r => r.SiteId == null)?.State;
        return state == "on";
    }

    private static void CheckDuration(int? requested, PermitTemplateVersion version, Dictionary<string, string[]> errors)
    {
        if (requested is null)
        {
            if (version.DurationRequired) errors["requestedDurationMinutes"] = ["Give the authorized duration in minutes."];
            return;
        }

        if (requested < 1) errors["requestedDurationMinutes"] = ["The duration is at least 1 minute."];
        else if (!PermitR12Rules.DurationWithin(requested.Value, version.MaxDurationMinutes)) throw DurationExceeds(version);
    }

    private static CodedException DurationExceeds(PermitTemplateVersion version) =>
        new(Unprocessable, PermitR12Codes.DurationExceeds, $"The duration is at most {version.MaxDurationMinutes} minutes for this permit.",
            new Dictionary<string, object?> { ["field"] = "requestedDurationMinutes", ["maxDurationMinutes"] = version.MaxDurationMinutes });

    /// <summary>A save that maps the M120 duration rule (23514 ck_work_order_permit_duration_max) to its code.</summary>
    private async Task SaveMappedAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: Run12PermitValues.DurationMax })
        {
            throw new CodedException(Unprocessable, PermitR12Codes.DurationExceeds, "The duration is longer than this permit allows.",
                new Dictionary<string, object?> { ["field"] = "requestedDurationMinutes" });
        }
    }

    /// <summary>
    /// S17e (F669): a person field names a user of the organization; with a role_code the user holds that role at the site (a role template
    /// instance there), 422 permit_person_role_missing otherwise. The person a slot names as its signer (signer_field) may instead be a person
    /// who may sign at the site (work_orders.sign): the role is then checked at the signature (403 permit_signer_role_missing, SAF-01 AC3).
    /// </summary>
    private async Task PersonFieldsAsync(PermitTemplateVersion version, string? valuesJson, Guid site, CancellationToken ct)
    {
        var values = PermitRules.ParseValues(valuesJson);
        if (values is null) return;
        var signerFields = PermitRules.Slots(version).Select(s => s.SignerField).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var f in PermitRules.Fields(version).Where(f => f.Type == PermitR12Rules.KindPerson && f.Key is not null))
        {
            if (!PermitR12Rules.TryPerson(PermitR12Rules.Text(values[f.Key!]), out var user)) continue;
            if (!await db.Set<AppUser>().AsNoTracking().AnyAsync(u => u.Id == user, ct))
                throw new ValidationException($"fieldValues.{f.Key}", $"Choose a person of your organization for {f.Label}.");
            if (f.RoleCode is not { } role || await HoldsRoleAsync(db, user, role, site, ct)) continue;
            if (signerFields.Contains(f.Key!) && (await access.OfUserAsync(user, ct)).HasForSite(Areas.WorkOrders, Actions.Sign, site)) continue;
            throw new CodedException(Unprocessable, PermitR12Codes.PersonRoleMissing, $"The person named in {f.Label} does not hold the {Words(role)} role at this site.",
                new Dictionary<string, object?> { ["field"] = $"fieldValues.{f.Key}", ["roleCode"] = role });
        }
    }

    /// <summary>F669 (RS roles): a permit role is held through a role created from the role template of that code, assigned at the site.</summary>
    internal static Task<bool> HoldsRoleAsync(AppDbContext db, Guid userId, string roleCode, Guid site, CancellationToken ct) =>
        (from r in db.Set<Role>().AsNoTracking()
         join a in db.Set<RoleAssignment>().AsNoTracking() on r.Id equals a.RoleId
         join sc in db.Set<SiteScope>().AsNoTracking() on a.SiteScopeId equals sc.Id
         where r.TemplateCode == roleCode && r.Status == "active" && a.UserId == userId && a.EffectiveTo == null
               && (sc.AppliesToAll || db.Set<SiteScopeSite>().Any(x => x.SiteScopeId == sc.Id && x.SiteId == site))
         select r.Id).AnyAsync(ct);

    /// <summary>A role code read as words ("entry_supervisor" is "entry supervisor").</summary>
    private static string Words(string code) => code.Replace('_', ' ');

    // ------------------------------------------------------------------------------------------------ read

    public async Task<PermitDetailView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var (p, site) = await VisibleAsync(id, track: false, ct);
        return await DetailAsync(p, site, ct);
    }

    /// <summary>
    /// GET /permits/status (T5, PD4): the permits of a work order (its own and the linked ones) or of a subject, with the instant read and how
    /// long the answer counts as verified (platform.offline_status permit_status_staleness_minutes). A subject or order the caller cannot see: 404.
    /// </summary>
    [RuleGoverned] // staleness minutes from platform.offline_status
    public async Task<PermitStatusView> StatusAsync(Guid? workOrderId, string? subjectKind, Guid? subjectId, CancellationToken ct = default)
    {
        List<WorkOrderPermit> permits;
        if (workOrderId is { } wid)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == wid, ct) ?? throw new NotFoundException(SubjectEntity);
            await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, SubjectEntity, ct);
            var linked = db.Set<PermitLink>().AsNoTracking().Where(l => l.TargetWorkOrderId == wid && l.EndedAt == null).Select(l => l.PermitId);
            permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.WorkOrderId == wid || linked.Contains(p.Id)).ToListAsync(ct);
            // R5-FIX R5-4: a linked permit whose own site the caller cannot see is left out of the answer (display only; the gate counts it)
            var shown = await PermitSiteVisibility.VisibleIdsAsync(db, access, permits, ct);
            permits = [.. permits.Where(p => shown.Contains(p.Id))];
        }
        else
        {
            var kind = WorkOrderService.Clean(subjectKind);
            if (kind is not (R5Values.SubjectAsset or R5Values.SubjectLocation) || subjectId is not { } sid) throw new NotFoundException(SubjectEntity);
            await SubjectSiteAsync(kind, sid, ct, visibleOnly: true);
            permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.SubjectKind == kind && p.SubjectId == sid).ToListAsync(ct);
        }

        var now = await NowAsync(ct); // Run 9 Gate 4 H4 (K749): asOf, current and status read the database clock
        var minutes = DefaultStalenessMinutes;
        if (await rules.TryGetAsync(StatusRuleSet, StalenessKey, DateOnly.FromDateTime(now.UtcDateTime), ct) is { Number: { } n } && n >= 1) minutes = (int)n;
        var templateIds = permits.Select(p => p.PermitTemplateId).Distinct().ToList();
        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var versionIds = permits.Where(p => p.PermitTemplateVersionId != null).Select(p => p.PermitTemplateVersionId!.Value).Distinct().ToList();
        var versions = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var items = permits.OrderBy(p => p.CreatedAt).Select(p =>
        {
            var t = templates.GetValueOrDefault(p.PermitTemplateId);
            var v = p.PermitTemplateVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            var status = p.Status == SignatureValues.PermitCurrent && !PermitRules.IsCurrent(p, now) ? SignatureValues.PermitExpired : p.Status;
            // Run 12 R2c (SAF-52, S17m, F510): the version's offline start data; the staleness is the version's limit, else the organization rule
            return new PermitStatusItem(p.Id, t?.Name ?? string.Empty, p.PermitNumber, status, p.ExpiresAt, v?.HardStop ?? t?.LegallyRequired ?? true, PermitRules.IsCurrent(p, now))
            {
                OfflineAllowed = v?.OfflineStartAllowed ?? false, StalenessMinutes = v?.OfflineStalenessMinutes ?? minutes,
            };
        }).ToList();
        // Run 9 Gate 4 L1: the answer is never "verified" past the earliest expiry of a current permit in it
        return new PermitStatusView(now, PermitRules.VerifiedUntil(now, minutes, permits), minutes, items);
    }

    // ------------------------------------------------------------------------------------------------ field values

    /// <summary>
    /// PUT /permits/{id}: the field values of a pending or current permit (the version's fields); audited workorders.permit.updated. R5-FIX R5-1:
    /// what a signer signed stays what is stored: the permit row is locked as for a slot signing, and once any slot of the permit is signed the
    /// values are frozen (409 permit_signed_fields_frozen; a changed permit is a new permit).
    /// </summary>
    /// <remarks>
    /// Run 12 R2 (S17 b e h): a draft keeps saving with empty required fields; a person field names a user holding its role; the requested duration
    /// changes while pending only (the new setter and the database clock recorded, workorders.permit.duration_set); after activation 409
    /// permit_duration_fixed. A request without fieldValues keeps the values.
    /// </remarks>
    public async Task<PermitDetailView> UpdateFieldsAsync(Guid id, UpdatePermitFields req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (_, site) = await VisibleAsync(id, track: false, ct);
        await RegulatedActorGuardAsync(id, "update", ct); // Run 12 Gate 4 (CSE-22, F1064): every permit write is a person's (visibility first, F880 order)
        await EnsureRightsAsync(site, ct);
        // the same row lock as SignSlotAsync: a signing and a field change of one permit are serialized and decided on committed rows
        await LockAsync(id, ct);
        var p = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == id, ct);
        await db.Entry(p).ReloadAsync(ct);
        await EnsureOrderOpenAsync(p, ct);
        if (req.RequestedDurationMinutes is not null && p.Status != R5Values.PermitPending)
            throw new CodedException(Conflict, PermitR12Codes.DurationFixed, "The permit is active; its authorized duration no longer changes.");
        if (req.FieldValues is not null && await db.Set<RecordSignature>().AsNoTracking().AnyAsync(r => r.WorkOrderPermitId == id, ct))
            throw new CodedException(Conflict, PermitR5Codes.SignedFieldsFrozen,
                "A slot of this permit is signed; its field values no longer change. A changed permit needs a new permit.");
        if (p.Status != SignatureValues.PermitCurrent && p.Status != R5Values.PermitPending) throw new ConflictException($"This permit is {p.Status}; it no longer changes.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != p.RowVersion) throw new ConcurrencyException();
        var version = await VersionAsync(p, ct) ?? throw new ConflictException("This permit has no version fields.");
        var errors = new Dictionary<string, string[]>();
        var values = req.FieldValues is null ? p.FieldValues : PermitRules.FieldValues(version, req.FieldValues, errors, draft: PermitRules.ActivatesAtSigning(version));
        CheckDuration(req.RequestedDurationMinutes, version, errors);
        if (errors.ContainsKey("requestedDurationMinutes") && req.RequestedDurationMinutes is null) errors.Remove("requestedDurationMinutes"); // a PUT keeps the duration
        if (errors.Count > 0) throw new ValidationException(errors);
        if (req.FieldValues is not null) await PersonFieldsAsync(version, values, site, ct);
        var before = p.FieldValues;
        p.FieldValues = values;
        var durationChanged = req.RequestedDurationMinutes is { } minutes && (minutes != p.RequestedDurationMinutes || p.DurationSetBy != Me);
        if (durationChanged)
        {
            p.RequestedDurationMinutes = req.RequestedDurationMinutes;
            p.DurationSetBy = Me;
            p.DurationSetAt = await NowAsync(ct);
        }

        await SaveMappedAsync(ct);
        if (req.FieldValues is not null)
        {
            await audit.WriteAsync(new AuditEntry(PermitR5Events.PermitUpdated, SignatureEntityTypes.Permit, p.Id, new { field_values = PermitRules.ParseValues(before) },
                new { field_values = PermitRules.ParseValues(values), permit_number = p.PermitNumber }, SiteId: site, FieldName: "field_values"), ct);
        }

        if (durationChanged)
        {
            await audit.WriteAsync(new AuditEntry(PermitR12Events.DurationSet, SignatureEntityTypes.Permit, p.Id, null,
                new { permit_id = p.Id, requested_duration_minutes = p.RequestedDurationMinutes, max_duration_minutes = version.MaxDurationMinutes, duration_set_at = p.DurationSetAt, permit_number = p.PermitNumber },
                SiteId: site), ct);
        }

        return await DetailAsync(p, site, ct);
    }

    // ------------------------------------------------------------------------------------------------ signer slots (PEN-34-AC5)

    /// <summary>POST /permits/{id}/slots/{n}/sign: the slot's signature through the R3 path; the last required slot activates the permit once.</summary>
    public async Task<PermitDetailView> SignSlotAsync(Guid id, int slotNo, SignPermitSlot req, CancellationToken ct = default)
    {
        await RegulatedActorGuardAsync(id, "sign", ct); // F502: a non-person signer is refused with one row (before the Run 9 signing refusal path)
        if (!IsPerson) throw new CodedException(Forbidden, "signature_human_only", "Only a person signs a permit.");
        var (_, site) = await VisibleAsync(id, track: false, ct);
        try
        {
            return await SignSlotVisibleAsync(id, site, slotNo, req, ct);
        }
        catch (CodedException ex) when (ex.Code is not (null or SignatureCodes.CredentialInvalid or SignatureCodes.Throttled
                                                         or SignatureCodes.RoleNotHeld or Wrenchwell.Modules.Identity.Contracts.IdentityR4Codes.QualificationRequired))
        {
            // Run 9 Gate 4 S4: a refusal of a slot signing once the caller is known is audited (records.signature.refused naming the permit: ids
            // and the code, never a typed value) in a unit of its own, as the pack record slot signing does; a wrong factor and the throttle are
            // audited by the ceremony itself. Review R2-4: a refusal that already wrote its own row (H3 signature_role_not_held: attempt_failed;
            // qualification_required: identity.qualification.signing_blocked) is not audited a second time here (one row per refusal)
            await refusals.WriteAsync(new AuditEntry(Wrenchwell.Modules.Retention.Contracts.RecordSigningEvents.Refused, SignatureEntityTypes.Permit, id, null,
                new { work_order_permit_id = id, slot_no = slotNo, code = ex.Code, signer_user_id = actor.ActorId }, null, SiteId: site), ct);
            throw;
        }
    }

    private async Task<PermitDetailView> SignSlotVisibleAsync(Guid id, Guid site, int slotNo, SignPermitSlot req, CancellationToken ct)
    {
        // Run 9 Gate 4 S6: an external account (sign-only or read) never signs a permit slot, whatever its role was given (re-checked here)
        if (await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct))
            throw new CodedException(Forbidden, SignatureCodes.NotExpected, "An external account signs only the record slots it is assigned.");
        await access.EnsureAsync(Areas.WorkOrders, Actions.Sign, site, "You cannot sign permits at this site.", ct);
        // Run 9 Gate 4 review R1-2 (K769): the row version the signer read is required (what is signed is what was read); compared under the lock below
        if (req.RowVersion is not { } seen) throw new ValidationException("rowVersion", "Send the row version of the permit you read.");
        // two signings of one permit are serialized: slot order, one signature per slot and the activation are decided on committed rows
        await LockAsync(id, ct);
        var p = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == id, ct);
        await db.Entry(p).ReloadAsync(ct);
        // Run 9 Gate 4 S7: the row version the signer read is compared under the lock (what is signed is what was read); stale = 409
        if (seen != p.RowVersion)
            throw new CodedException(Conflict, Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.RecordVersionChanged, Wrenchwell.Modules.Retention.Contracts.RecordSigningCodes.VersionChangedText);
        await EnsureOrderOpenAsync(p, ct);
        var version = await VersionAsync(p, ct);
        var slots = PermitRules.Slots(version);
        var slot = slots.SingleOrDefault(s => s.SlotNo == slotNo) ?? throw new CodedException(Unprocessable, PermitR5Codes.SlotUnknown, $"This permit has no slot {slotNo}.");
        if (p.Status != R5Values.PermitPending && p.Status != SignatureValues.PermitCurrent)
            throw new CodedException(Conflict, PermitR5Codes.NotPending, $"This permit is {p.Status}; its slots are no longer signed.");
        var signed = await db.Set<RecordSignature>().AsNoTracking().Where(r => r.WorkOrderPermitId == id).ToListAsync(ct);
        if (signed.Any(r => r.SlotNo == slotNo)) throw new CodedException(Conflict, PermitR5Codes.SlotAlreadySigned, $"Slot {slotNo} ({slot.Meaning}) is already signed.");
        var missing = slots.Where(s => s.SlotNo < slotNo && s.Required == true && signed.All(r => r.SlotNo != s.SlotNo)).OrderBy(s => s.SlotNo).FirstOrDefault();
        if (missing is not null) throw new CodedException(Conflict, PermitR5Codes.SlotOrder, $"Slot {missing.SlotNo} ({missing.Meaning}) must be signed before slot {slotNo}.");
        // D11 separation of duties: one person signs one slot of a permit
        if (signed.Any(r => r.SignerUserId == actor.ActorId))
            throw new CodedException(Conflict, PermitR5Codes.SlotSameSigner, "You already signed another slot of this permit; a different person signs this one.");

        // Run 12 R2 (S17b, F503): a draft is complete before anyone signs it: every empty required field is named (never only the first)
        var values = PermitRules.ParseValues(p.FieldValues);
        if (p.Status == R5Values.PermitPending && version is not null && PermitR12Rules.MissingAtSigning(PermitRules.Fields(version), values) is { Count: > 0 } empty)
            throw FieldRequired(empty);

        // Run 12 R2 (S17e, F669): the slot's role is held at the site (a role template instance), and the slot's signer is the person it names
        if (slot.RoleCode is { } roleCode && !await HoldsRoleAsync(db, actor.ActorId, roleCode, site, ct))
            throw new CodedException(Forbidden, PermitR12Codes.SignerRoleMissing, $"You do not hold the {Words(roleCode)} role at this site.",
                new Dictionary<string, object?> { ["slotNo"] = slotNo, ["roleCode"] = roleCode });
        if (slot.SignerField is { } signerField
            && (!PermitR12Rules.TryPerson(PermitR12Rules.Text(values?[signerField]), out var named) || named != actor.ActorId))
        {
            var label = PermitRules.Fields(version).FirstOrDefault(f => f.Key == signerField)?.Label ?? signerField;
            throw new CodedException(Forbidden, PermitR12Codes.SignerNotNamed, $"Slot {slotNo} ({slot.Meaning}) is signed by the person named in {label}.",
                new Dictionary<string, object?> { ["slotNo"] = slotNo, ["field"] = signerField });
        }

        // Run 9 Gate 4 H3: a slot naming one of the signer roles is signed only by a person who may hold it at the permit's site (the step
        // route's rule and status, fork K764: 403 signature_role_not_held, audited in a unit of its own); a free-text role stays a label
        // (review R1-5: the one rule, WorkAccess.MayHoldSignerRoleAsync, shared with the step signature)
        if (slot.SignerRole is { } role && SignatureValues.SignerRoles.Contains(role) && !await access.MayHoldSignerRoleAsync(role, site, ct))
        {
            await refusals.WriteAsync(new AuditEntry(SignatureEvents.AttemptFailed, SignatureEntityTypes.Permit, p.Id, null,
                new { permit_id = p.Id, slot_no = slotNo, signer_user_id = actor.ActorId, code = SignatureCodes.RoleNotHeld, claimed_role = role }, "Signer role refused", SiteId: site), ct);
            throw new CodedException(Forbidden, SignatureCodes.RoleNotHeld, $"Slot {slotNo} ({slot.Meaning}) is signed by a person who holds the {role} role at this site.");
        }

        // Run 9 Gate 4 H3: the qualification requirements of the permit's template at signing (a block row refuses 409 qualification_required)
        var required = await qualifications.ForPermitTemplateAsync(p.PermitTemplateId, Wrenchwell.Modules.Identity.Contracts.QualificationScopes.AtSigning, ct);
        // Run 15 R6 (F1695): an acknowledged warning is recorded only after the slot signature lands (below), never before the ceremony
        var qualificationOverride = await qualifications.CheckSigningDeferredAsync(actor.ActorId, required, Clean(req.QualificationAckReason), SignatureEntityTypes.Permit, p.Id, site, ct);

        // Run 9 Gate 4 H2: the signing that activates a pack permit needs the pack in force at the site (the guard waits for a concurrent
        // switch-off, FOR SHARE); checked before anything is stored, so a refusal leaves the permit pending and unsigned
        var activates = p.Status == R5Values.PermitPending && version is not null
                        && slots.Where(s => s.Required == true).All(s => s.SlotNo == slotNo || signed.Any(r => r.SlotNo == s.SlotNo));
        if (activates && await db.Set<PermitTemplate>().AsNoTracking().Where(t => t.Id == p.PermitTemplateId).Select(t => t.PackId).SingleOrDefaultAsync(ct) is { } packId)
            await packGuard.EnsureActiveAsync(packId, site, ct);

        var content = PermitSignedContent.Build(p.FieldValues, slot.Meaning, p.Id, p.PermitNumber, p.PermitTemplateId, p.PermitTemplateVersionId, slot.SignerRole, slotNo,
            p.SubjectId, p.SubjectKind, p.WorkOrderId); // Run 9 Gate 4 S7: the one builder (verify rebuilds the same content)
        PermitSignatureResult sig;
        try
        {
            sig = await signatures.SignSlotAsync(p.Id, slotNo, slot.Meaning!, site, Clean(req.Password) ?? Clean(req.Credential), Clean(req.SecondFactorCode) ?? Clean(req.SecondFactor),
                content, p.RowVersion, ct); // Run 9 Gate 4 S7: record_version is the permit row version signed
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new CodedException(Conflict, PermitR5Codes.SlotAlreadySigned, $"Slot {slotNo} ({slot.Meaning}) is already signed.");
        }

        if (qualificationOverride is not null) await qualifications.RecordOverrideAsync(qualificationOverride, ct); // Run 15 R6 (F1695): the signature landed
        await audit.WriteAsync(new AuditEntry(PermitR5Events.SlotSigned, SignatureEntityTypes.Permit, p.Id, null,
            new { slot_no = slotNo, meaning = slot.Meaning, signer_role = slot.SignerRole, signature_id = sig.SignatureId, signer_user_id = sig.SignerUserId, signed_at = sig.SignedAt, permit_number = p.PermitNumber },
            SiteId: site), ct);

        if (activates && version is not null)
        {
            p.Status = SignatureValues.PermitCurrent;
            // K742 (G1): activation carries the database clock; the expiry is computed from it. Run 9 Gate 4 S3 (K760): one database instant per
            // operation, so the activation is the instant of the signature that activated it (its signed_at, the port's database clock read)
            var now = sig.SignedAt;
            dbNow = now; // Run 9 Gate 4 H4: the request's permit instant is the activation's
            p.IssuedAt = now;
            p.ExpiresAt = PermitR12Rules.ExpiresAt(now, p.RequestedDurationMinutes, version.MaxDurationMinutes); // Run 12 R2 (S17h): the planner's duration
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(PermitR5Events.Activated, SignatureEntityTypes.Permit, p.Id, new { status = R5Values.PermitPending },
                new { status = p.Status, issued_at = p.IssuedAt, expires_at = p.ExpiresAt, version_no = version.VersionNo, permit_number = p.PermitNumber }, SiteId: site), ct);
            log.LogInformation("Permit {PermitId} activated by the last required slot", p.Id);
        }

        return await DetailAsync(p, site, ct);
    }

    private static CodedException FieldRequired(IReadOnlyList<PermitFieldDef> missing) =>
        new(Unprocessable, PermitR12Codes.FieldRequired, PermitR12Rules.MissingMessage(missing),
            new Dictionary<string, object?> { ["fields"] = missing.Select(f => new { key = f.Key, label = f.Label }).ToArray() });

    // ------------------------------------------------------------------------------------------------ post-sign entries (S17c)

    /// <summary>
    /// POST /permits/{id}/entries: one value of a post_sign field of a CURRENT permit (409 permit_not_current otherwise; 422 permit_field_invalid
    /// for a field that is not post_sign): an append-only permit_field_entry, seq 1 upward per field under the permit's row lock, entered_by the
    /// person, entered_at the database clock, the tester label (1 to 40). The version's anchor field is written once (409 anchor_already_set) and
    /// opens one minimum-wait clock when the wait applies; audited workorders.permit.field_entered (and workorders.permit.work_ended for the anchor).
    /// </summary>
    public async Task<PermitEntryView> AddEntryAsync(Guid id, AddPermitEntry req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await RegulatedActorGuardAsync(id, "entry", ct);
        var (_, site) = await VisibleAsync(id, track: false, ct);
        await EnsureRightsAsync(site, ct);
        await LockAsync(id, ct);
        var p = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == id, ct);
        await db.Entry(p).ReloadAsync(ct);
        await EnsureOrderOpenAsync(p, ct);
        if (p.Status != SignatureValues.PermitCurrent)
            throw new CodedException(Conflict, PermitR12Codes.NotCurrent, $"This permit is {p.Status}; entries are recorded on a current permit.");
        var version = await VersionAsync(p, ct) ?? throw new CodedException(Unprocessable, PermitR12Codes.FieldInvalid, "This permit has no fields entered after signing.");
        var (field, value) = CheckEntry(version, req.FieldKey, req.Value, req.TesterLabel, "");
        var existing = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == id).ToListAsync(ct);
        var isAnchor = version.AnchorField is { } anchorField && anchorField == field.Key;
        if (isAnchor) await EnsureAnchorWindowAsync(p, field, value, "", ct); // Run 12 Gate 4 (CSE-3, F1058)
        if (isAnchor && existing.Any(e => e.FieldKey == field.Key))
            throw new CodedException(Conflict, PermitR12Codes.AnchorSet, $"{field.Label} is already recorded; it is written once.");
        if (req.SupersedesEntryId is { } superseded && existing.All(e => e.Id != superseded || e.FieldKey != field.Key))
            throw new CodedException(Unprocessable, PermitR12Codes.FieldInvalid, "The corrected entry is not an entry of this field of this permit.");
        var entry = NewEntry(p, field, value, req.TesterLabel, req.OccurredAt, req.SupersedesEntryId, existing);
        db.Add(entry);
        await SaveEntriesAsync(ct);
        await db.Entry(entry).ReloadAsync(ct); // entered_at: the database clock of the insert
        await EntryAuditAsync(p, entry, site, ct);
        if (isAnchor) await AnchorAsync(p, version, field, entry, site, ct);
        var names = await NamesAsync([entry.EnteredBy], ct);
        return EntryView(entry, names);
    }

    /// <summary>The entry's field (a post_sign field of the version) and its typed value; 422 permit_field_invalid or a field error otherwise.</summary>
    private static (PermitFieldDef Field, string Value) CheckEntry(PermitTemplateVersion version, string? fieldKey, JsonNode? value, string? tester, string prefix)
    {
        var key = WorkOrderService.Clean(fieldKey);
        var field = PermitRules.Fields(version).FirstOrDefault(f => f.Key == key);
        if (field is null || field.PostSign != true)
        {
            throw new CodedException(Unprocessable, PermitR12Codes.FieldInvalid, $"{prefix}{(field is null ? "This permit has no such field" : $"{field.Label} is not entered after signing")}.",
                new Dictionary<string, object?> { ["field"] = "fieldKey" });
        }

        if (tester is { } t && (string.IsNullOrWhiteSpace(t) || t.Trim().Length > TesterLabelMax))
            throw new ValidationException("testerLabel", $"Keep the tester's initials or name to 1 to {TesterLabelMax} characters.");
        var errors = new Dictionary<string, string[]>();
        var stored = PermitRules.FieldValues(new PermitTemplateVersion
        {
            FieldsSchema = System.Text.Json.JsonSerializer.Serialize(new[] { field with { PostSign = null, Required = true } }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)),
        }, new JsonObject { [field.Key!] = value?.DeepClone() }, errors);
        if (errors.Count > 0 || stored is null)
            throw new ValidationException("value", errors.Values.SelectMany(m => m).FirstOrDefault() ?? $"Enter {field.Label}.");
        return (field, (string)JsonNode.Parse(stored)![field.Key!]!);
    }

    private PermitFieldEntry NewEntry(WorkOrderPermit p, PermitFieldDef field, string value, string? tester, DateTimeOffset? occurredAt, Guid? supersedes,
        IReadOnlyCollection<PermitFieldEntry> existing) => new()
    {
        Id = Ids.New(), WorkOrderPermitId = p.Id, FieldKey = field.Key!, EntrySeq = existing.Where(e => e.FieldKey == field.Key).Select(e => e.EntrySeq).DefaultIfEmpty(0).Max() + 1,
        Value = JsonValue.Create(value).ToJsonString(), TesterLabel = tester?.Trim(), OccurredAt = occurredAt, EnteredBy = Me, ActorKind = Run9RecordValues.HumanActor,
        SupersedesEntryId = supersedes,
    };

    /// <summary>Saves entries mapping the M119 refusals: a second correction of one entry 409, an entry on a cancelled permit 409 permit_already_closed.</summary>
    private async Task SaveEntriesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException pg)
        {
            throw pg.ConstraintName switch
            {
                Run12PermitValues.EntrySupersedesUnique => new CodedException(Conflict, PermitR12Codes.FieldInvalid, "That entry is already corrected."),
                Run12PermitValues.EntrySupersedesSamePermit => new CodedException(Unprocessable, PermitR12Codes.FieldInvalid, "The corrected entry is not an entry of this permit."),
                Run12PermitValues.EntrySeqUnique => new CodedException(Conflict, PermitR12Codes.AnchorSet, "Another entry of this field was recorded at the same time; try again."),
                Run12PermitValues.EntryPermitCancelled => new CodedException(Conflict, PermitR12Codes.AlreadyClosed, "This permit is cancelled; it takes no entries."),
                _ when pg.MessageText.Contains(Run12PermitValues.EntryPermitCancelled, StringComparison.Ordinal) =>
                    new CodedException(Conflict, PermitR12Codes.AlreadyClosed, "This permit is cancelled; it takes no entries."),
                _ => e,
            };
        }
    }

    private async Task EntryAuditAsync(WorkOrderPermit p, PermitFieldEntry entry, Guid site, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(PermitR12Events.FieldEntered, SignatureEntityTypes.Permit, p.Id, null,
            new
            {
                permit_id = p.Id, entry_id = entry.Id, field_key = entry.FieldKey, entry_seq = entry.EntrySeq, tester_label = entry.TesterLabel, entered_at = entry.EnteredAt,
                occurred_at = entry.OccurredAt, supersedes_entry_id = entry.SupersedesEntryId, permit_number = p.PermitNumber,
            }, SiteId: site), ct);

    /// <summary>S17 d i: the anchor recorded: workorders.permit.work_ended, and one minimum-wait clock from it when the wait applies (the condition holds).</summary>
    private async Task AnchorAsync(WorkOrderPermit p, PermitTemplateVersion version, PermitFieldDef field, PermitFieldEntry entry, Guid site, CancellationToken ct)
    {
        PermitR12Rules.TryDateTime(PermitR12Rules.Text(JsonNode.Parse(entry.Value)), out var anchorAt);
        var wait = PermitR12Rules.MinimumWait(PermitRules.Condition(version), PermitRules.ParseValues(p.FieldValues), version.AnchorField, anchorAt, version.MinWaitMinutes,
            p.IssuedAt, await NowAsync(ct));
        Guid? clockId = null;
        if (wait.EarliestCloseAt is { } earliest)
        {
            try
            {
                clockId = await DeadlineClocks.StartPermitWaitClockAsync(db, audit, p.Id, site, anchorAt, earliest, version.EarlyClose ?? R12Block, $"permit:{p.Id:D}:{field.Key}", ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                throw new CodedException(Conflict, PermitR12Codes.AnchorSet, $"{field.Label} is already recorded; it is written once.");
            }
        }

        await audit.WriteAsync(new AuditEntry(PermitR12Events.WorkEnded, SignatureEntityTypes.Permit, p.Id, null,
            new
            {
                permit_id = p.Id, field_key = field.Key, anchor_at = anchorAt, entry_id = entry.Id, minimum_wait_minutes = version.MinWaitMinutes, earliest_close_at = wait.EarliestCloseAt,
                clock_id = clockId, permit_number = p.PermitNumber,
            }, SiteId: site), ct);
    }

    private const string R12Block = "block";

    private static PermitEntryView EntryView(PermitFieldEntry e, IReadOnlyDictionary<Guid, string> names) =>
        new(e.Id, e.FieldKey, e.EntrySeq, JsonNode.Parse(e.Value), e.TesterLabel, e.EnteredBy, names.GetValueOrDefault(e.EnteredBy), e.EnteredAt, e.OccurredAt, e.SupersedesEntryId);

    private async Task<Dictionary<Guid, string>> NamesAsync(IReadOnlyCollection<Guid> users, CancellationToken ct) =>
        await db.Set<AppUser>().AsNoTracking().Where(u => users.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

    // ------------------------------------------------------------------------------------------------ cancel (PEN-34-AC6; S17 c d f g, S34, S37)

    /// <summary>POST /permits/{id}/cancel {reason}: a pending or current permit is cancelled with a reason; the minimum wait applies (block or reason).</summary>
    /// <remarks>Run 12 R2: the one cancel core (<see cref="CancelCoreAsync"/>, also behind the work-order route, F525).</remarks>
    public async Task<PermitDetailView> CancelAsync(Guid id, CancelPermit req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        // Run 12 Gate 4 (CSE-33, Developer ruling F1064, the F880 order): the permit is loaded under visibility FIRST (a permit the caller cannot
        // see answers the unknown-id 404 with no refusal row), then the person-only guard with exactly one refusal row
        var (_, site) = await VisibleAsync(id, track: false, ct);
        await RegulatedActorGuardAsync(id, "cancel", ct);
        var p = await CancelCoreAsync(id, site, req, null, ct);
        return await DetailAsync(p, site, ct);
    }

    private sealed record Cancelling(WorkOrderPermit Permit, PermitTemplateVersion? Version, PermitTemplate? Template, string Reason, string? Basis, string? Override, bool Early,
        string From);

    /// <summary>
    /// The ONE cancel core (S17 c d f g, F525). Under the permit's row lock (then its open depends_on children's, in id order): a cancelled permit
    /// answers 409 permit_already_closed; on a closed order only an expired permit is cancelled (S37); the authority (the version's cancel role at
    /// the site, else permits.administer with an override reason, else 403); the at-cancel entries and the required post-sign fields; the minimum
    /// wait (from the anchor when the version names one and the condition holds); a decision for every open child (each cancelled child under
    /// its own rules, named in any refusal). Then, in this order: the entries, the children, the parent (cancelled_at the database clock after the
    /// entries), the audit rows and the retention stamps (F527). Any failure rolls everything back.
    /// </summary>
    internal async Task<WorkOrderPermit> CancelCoreAsync(Guid id, Guid site, CancelPermit req, int? rowVersion, CancellationToken ct)
    {
        var reason = Clean(req.Reason) ?? throw new ValidationException("reason", "Give the reason for cancelling the permit.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        await LockAsync(id, ct);
        var p = await db.Set<WorkOrderPermit>().SingleAsync(x => x.Id == id, ct);
        await db.Entry(p).ReloadAsync(ct);
        if (rowVersion is { } rv && rv != p.RowVersion) throw new ConcurrencyException();
        var parent = await PrepareCancelAsync(p, site, reason, req.OverrideReason, req.Entries ?? [], prefix: "", ct);

        // SAF-51: every open depends_on child has a decision; a decision names an open child and cancel or keep
        var links = await db.Set<PermitLink>().AsNoTracking()
            .Where(l => l.PermitId == p.Id && l.LinkKind == PermitR12Values.DependsOn && l.EndedAt == null && l.TargetPermitId != null).ToListAsync(ct);
        var childIds = links.Select(l => l.TargetPermitId!.Value).Distinct().OrderBy(g => g).ToList();
        foreach (var c in childIds) await LockAsync(c, ct);
        var children = childIds.Count == 0 ? [] : await db.Set<WorkOrderPermit>().Where(x => childIds.Contains(x.Id)).ToListAsync(ct);
        foreach (var c in children) await db.Entry(c).ReloadAsync(ct);
        var decisions = req.ChildDecisions ?? [];
        foreach (var d in decisions)
        {
            var action = WorkOrderService.Clean(d.Action);
            if (d.ChildPermitId is not { } cid || children.All(c => c.Id != cid) || action is not (PermitR12Values.DecisionCancel or PermitR12Values.DecisionKeep))
            {
                throw new CodedException(Unprocessable, PermitR12Codes.ChildDecisionInvalid,
                    "Each decision names an open linked permit of this permit and cancel or keep.", new Dictionary<string, object?> { ["childPermitId"] = d.ChildPermitId });
            }
        }

        // Run 12 RF (r2 item 7): one decision per child (a child named twice would be cancelled twice or decided by the order of the list)
        if (decisions.GroupBy(d => d.ChildPermitId!.Value).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            var named = children.Single(c => c.Id == twice.Key);
            throw new CodedException(Unprocessable, PermitR12Codes.ChildDecisionDuplicate,
                $"Permit {named.PermitNumber ?? named.Id.ToString()} ({named.Id}) is decided more than once; give one decision per linked permit.",
                new Dictionary<string, object?> { ["childPermitId"] = named.Id });
        }

        var open = children.Where(c => c.Status is not SignatureValues.PermitCancelled).ToList();
        var undecided = open.Where(c => decisions.All(d => d.ChildPermitId != c.Id)).ToList();
        if (undecided.Count > 0)
        {
            // Run 12 Gate 4 (CSE-33): a child at a site the caller cannot see is never named (number, id, status or end); it is only counted
            var shown = await VisibleChildrenAsync(undecided, ct);
            var listed = await ChildViewsAsync(shown, ct);
            var hidden = undecided.Count - shown.Count;
            var text = listed.Count == 0 ? string.Empty : string.Join("; ", listed.Select(c => $"{c.PermitNumber ?? c.Name} ({c.PermitId}) {c.Status}"
                + (c.ExpiresAt is { } e ? $" until {e:yyyy-MM-dd'T'HH:mm'Z'}" : string.Empty)));
            if (hidden > 0) text += (text.Length == 0 ? string.Empty : "; ") + $"{hidden} linked permit{(hidden == 1 ? string.Empty : "s")} at a site you cannot see (ask a permit administrator of that site)";
            throw new CodedException(Conflict, PermitR12Codes.ChildrenOpen, "Decide for each open linked permit before cancelling this one: " + text + ".",
                new Dictionary<string, object?> { ["children"] = listed, ["hiddenChildren"] = hidden });
        }

        var cancelling = new List<Cancelling>();
        var kept = new List<WorkOrderPermit>();
        foreach (var d in decisions)
        {
            var child = children.Single(c => c.Id == d.ChildPermitId);
            if (child.Status == SignatureValues.PermitCancelled)
                throw new CodedException(Conflict, PermitR12Codes.AlreadyClosed, $"Permit {child.PermitNumber ?? child.Id.ToString()} is already cancelled.");
            if (WorkOrderService.Clean(d.Action) == PermitR12Values.DecisionKeep)
            {
                kept.Add(child);
                continue;
            }

            var childSite = await SiteOfAsync(child, ct) ?? site;
            cancelling.Add(await PrepareCancelAsync(child, childSite, Clean(d.Reason) ?? reason, req.OverrideReason, [], prefix: $"Permit {child.PermitNumber ?? child.Id.ToString()}: ", ct));
        }

        if (parent.Version is { CancelRequiresSignature: true })
            await signatures.VerifyFactorsAsync(p.Id, site, Clean(req.Password) ?? Clean(req.Credential), Clean(req.SecondFactorCode) ?? Clean(req.SecondFactor), ct);
        // Run 12 Gate 4 (CSE-20): a cascaded child whose own version needs a cancel signature is verified too (the caller's factors, at the child's site)
        foreach (var c in cancelling.Where(c => c.Version is { CancelRequiresSignature: true }))
        {
            await signatures.VerifyFactorsAsync(c.Permit.Id, await SiteOfAsync(c.Permit, ct) ?? site, Clean(req.Password) ?? Clean(req.Credential),
                Clean(req.SecondFactorCode) ?? Clean(req.SecondFactor), ct);
        }

        // the at-cancel entries first (a cancelled permit takes none, M119), then the children, then the parent
        if (req.Entries is { Count: > 0 } entries && parent.Version is { } pv)
        {
            var existing = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == p.Id).ToListAsync(ct);
            var added = new List<PermitFieldEntry>();
            foreach (var e in entries)
            {
                var (field, value) = CheckEntry(pv, e.FieldKey, e.Value, e.TesterLabel, "");
                var entry = NewEntry(p, field, value, e.TesterLabel, e.OccurredAt, null, [.. existing, .. added]);
                added.Add(entry);
                db.Add(entry);
            }

            await SaveEntriesAsync(ct);
            foreach (var entry in added)
            {
                await db.Entry(entry).ReloadAsync(ct);
                await EntryAuditAsync(p, entry, site, ct);
            }
        }

        var at = await DbClock.NowAsync(db, ct); // after the entries: cancelled_at is never before an at-cancel entry's entered_at
        foreach (var c in cancelling) await ApplyCancelAsync(c, await SiteOfAsync(c.Permit, ct) ?? site, at, parentId: p.Id, ct);
        foreach (var k in kept)
        {
            await audit.WriteAsync(new AuditEntry(PermitR12Events.ChildKept, SignatureEntityTypes.Permit, k.Id, null,
                new { child_permit_id = k.Id, parent_permit_id = p.Id, child_permit_number = k.PermitNumber, parent_permit_number = p.PermitNumber, status = k.Status, expires_at = k.ExpiresAt },
                reason, SiteId: await SiteOfAsync(k, ct) ?? site), ct);
        }

        await ApplyCancelAsync(parent, site, at, parentId: null, ct);
        log.LogInformation("Permit {PermitId} cancelled ({Children} children cancelled, {Kept} kept)", p.Id, cancelling.Count, kept.Count);
        return p;
    }

    /// <summary>The checks of one permit's cancel (nothing written): state, sealed order, authority, at-cancel fields, minimum wait.</summary>
    private async Task<Cancelling> PrepareCancelAsync(WorkOrderPermit p, Guid site, string reason, string? overrideReason, IReadOnlyList<AddPermitEntry> entries, string prefix,
        CancellationToken ct)
    {
        if (p.Status == SignatureValues.PermitCancelled)
            throw new CodedException(Conflict, PermitR12Codes.AlreadyClosed, $"{prefix}This permit is already cancelled.");
        if (p.WorkOrderId is { } wid)
        {
            var status = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => w.Status).SingleAsync(ct);
            // S37 (F526): on a closed order only the past-end permit is cancelled (the seal lets exactly that through); nothing else changes
            if (S.IsSealed(status) && (p.Status != SignatureValues.PermitExpired || entries.Count > 0))
                throw new CodedException(Conflict, WorkOrderCodes.Sealed, $"{prefix}This work order is closed; its permits no longer change.");
        }

        var version = await VersionAsync(p, ct);
        var template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == p.PermitTemplateId, ct);
        var (basis, overrideText) = await AuthorityAsync(version, site, overrideReason, prefix, ct);
        if (version is not null)
        {
            foreach (var e in entries)
            {
                var (field, value) = CheckEntry(version, e.FieldKey, e.Value, e.TesterLabel, prefix);
                if (version.AnchorField == field.Key) await EnsureAnchorWindowAsync(p, field, value, prefix, ct); // Run 12 Gate 4 (CSE-3, F1058): the cancel body too
            }

            var keys = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == p.Id).Select(e => e.FieldKey).Distinct().ToListAsync(ct);
            // Run 12 RF (r2 item 6): the anchor is written once at cancel too (the AddEntryAsync rule): not when it is recorded, not twice in one body
            if (version.AnchorField is { } anchor && entries.Count(e => WorkOrderService.Clean(e.FieldKey) == anchor) is var atCancel and > 0 && (atCancel > 1 || keys.Contains(anchor)))
            {
                var label = PermitRules.Fields(version).FirstOrDefault(f => f.Key == anchor)?.Label ?? anchor;
                throw new CodedException(Conflict, PermitR12Codes.AnchorSet, $"{prefix}{label} is already recorded; it is written once.");
            }

            keys.AddRange(entries.Select(e => WorkOrderService.Clean(e.FieldKey)).OfType<string>());
            // the anchor field is the minimum wait's to name (409 permit_anchor_missing, S17d), never a generic at-cancel refusal
            if (version.AnchorField is { } anchorKey) keys.Add(anchorKey);
            var missing = PermitR12Rules.MissingAtCancel(PermitRules.Fields(version), PermitRules.ParseValues(p.FieldValues), keys);
            if (missing.Count > 0)
            {
                throw new CodedException(Unprocessable, PermitR12Codes.FieldRequiredAtCancel,
                    $"{prefix}Enter {string.Join(", ", missing.Select(f => f.Label))} before cancelling this permit.",
                    new Dictionary<string, object?> { ["fields"] = missing.Select(f => new { key = f.Key, label = f.Label }).ToArray() });
            }
        }

        var early = await WaitAsync(p, version, site, entries, prefix, ct);
        return new Cancelling(p, version, template, reason, basis, overrideText, early, p.Status);
    }

    /// <summary>
    /// S17f: with a cancel role on the version, the caller holds it at the site (basis role) or holds permits.administer there and gives the
    /// override reason (basis administer; 422 override_reason_required without it); anyone else 403 permit_cancel_not_authorized. A version
    /// without a cancel role keeps the Run 9 rule (work_orders.execute or edit at the site), no basis recorded.
    /// </summary>
    private async Task<(string? Basis, string? Override)> AuthorityAsync(PermitTemplateVersion? version, Guid site, string? overrideReason, string prefix, CancellationToken ct)
    {
        if (version?.CancelSignerRole is not { } role)
        {
            await EnsureRightsAsync(site, ct);
            return (null, null);
        }

        if (await HoldsRoleAsync(db, actor.ActorId, role, site, ct)) return (PermitR12Values.BasisRole, null);
        if (await access.HasForSiteAsync(Areas.Permits, Actions.Administer, site, ct))
        {
            var text = Clean(overrideReason) ?? throw new CodedException(Unprocessable, PermitR12Codes.OverrideRequired,
                $"{prefix}You do not hold the {Words(role)} role here: give the reason you cancel this permit as a permit administrator.",
                new Dictionary<string, object?> { ["field"] = "overrideReason" });
            if (text.Length > ReasonMax) throw new ValidationException("overrideReason", $"Keep the reason to {ReasonMax} characters.");
            return (PermitR12Values.BasisAdminister, text);
        }

        throw new CodedException(Forbidden, PermitR12Codes.CancelNotAuthorized, $"{prefix}Only the {Words(role)} or a permit administrator can cancel this permit.",
            new Dictionary<string, object?> { ["roleCode"] = role });
    }

    /// <summary>
    /// S17d / PEN-34-AC6: the minimum wait of a current permit at its cancel. With an anchor field on the version: the condition from the version
    /// data; no anchor recorded 409 permit_anchor_missing; before anchor + the wait, block 409 (naming the earliest site time, "h:mm AM CDT") or
    /// reason (an early close). Without an anchor field the Run 9 rule stays (the wait runs from the issue). True = an early close.
    /// </summary>
    private async Task<bool> WaitAsync(WorkOrderPermit p, PermitTemplateVersion? version, Guid site, IReadOnlyList<AddPermitEntry> entries, string prefix, CancellationToken ct)
    {
        // Run 12 Gate 4 (CSE-6): an EXPIRED permit whose anchored wait applies keeps it (the fire watch after hot work does not end at the
        // permit's end): the recorded or given anchor, and on a closed order (where no entry can be recorded any more) its expired_at
        var expired = p.Status == SignatureValues.PermitExpired;
        if (version is null || (p.Status != SignatureValues.PermitCurrent && !(expired && version.AnchorField is not null))) return false;
        var now = await NowAsync(ct);
        if (version.AnchorField is not { } anchorField)
        {
            try
            {
                return await PermitRules.EnsureMinimumWaitAsync(db, p, version, site, now, ct);
            }
            catch (CodedException ex) when (prefix.Length > 0)
            {
                throw new CodedException(ex.Status, ex.Code!, prefix + ex.Message, ex.Extensions);
            }
        }

        var anchor = await AnchorOfAsync(p.Id, anchorField, entries, ct);
        if (anchor is null && expired && p.ExpiredAt is { } expiredAt && await OrderSealedAsync(p, ct)) anchor = expiredAt;
        var wait = PermitR12Rules.MinimumWait(PermitRules.Condition(version), PermitRules.ParseValues(p.FieldValues), anchorField, anchor, version.MinWaitMinutes, p.IssuedAt, now);
        switch (wait.Outcome)
        {
            case PermitMinimumWait.AnchorMissing:
                var label = PermitRules.Fields(version).FirstOrDefault(f => f.Key == anchorField)?.Label ?? anchorField;
                throw new CodedException(Conflict, PermitR12Codes.AnchorMissing, $"{prefix}Enter the time the {AnchorWords(label)} before cancelling this permit.",
                    new Dictionary<string, object?> { ["field"] = anchorField });
            case PermitMinimumWait.NotReached when version.EarlyClose != "reason":
                var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site).Select(s => s.TimeZone).SingleAsync(ct);
                var local = PermitRules.LocalTimeText(wait.EarliestCloseAt!.Value, zone);
                throw new CodedException(Conflict, PermitR5Codes.MinimumWait, $"{prefix}This permit can be closed from {local}; its minimum wait has not passed.",
                    new Dictionary<string, object?> { ["earliestCloseAt"] = wait.EarliestCloseAt, ["earliestCloseLocal"] = local });
            case PermitMinimumWait.NotReached:
                return true;
            default:
                return false;
        }
    }

    /// <summary>Run 12 Gate 4 (CSE-6): the permit's work order is closed (sealed): no entry can be recorded on it any more.</summary>
    private async Task<bool> OrderSealedAsync(WorkOrderPermit p, CancellationToken ct) =>
        p.WorkOrderId is { } wid && S.IsSealed(await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => w.Status).SingleAsync(ct));

    /// <summary>
    /// Run 12 Gate 4 (CSE-3, Developer ruling F1058; legal hard stop): a person-supplied end of work (the version's anchor field) lies between the
    /// permit's issue and the database clock now, each widened by the device tolerance (Run 12 Gate 4 regression triage, F1114: the lower bound
    /// takes the same 2 minutes as the upper bound, so an end entered at minute resolution in the issue minute is accepted); otherwise 422
    /// work_ended_at_invalid and nothing is written. The minimum wait then always counts from the recorded end.
    /// </summary>
    private async Task EnsureAnchorWindowAsync(WorkOrderPermit p, PermitFieldDef field, string value, string prefix, CancellationToken ct)
    {
        var now = await NowAsync(ct);
        var label = field.Label ?? field.Key ?? "The end of work";
        if (!PermitR12Rules.TryDateTime(value, out var at) || (p.IssuedAt is { } issued && at < issued.AddMinutes(-AnchorToleranceMinutes)) || at > now.AddMinutes(AnchorToleranceMinutes))
        {
            throw new CodedException(Unprocessable, PermitR12Codes.WorkEndedInvalid,
                $"{prefix}{label} must be between the permit's issue and now; it may be no more than {AnchorToleranceMinutes} minutes before the permit was issued and no more than {AnchorToleranceMinutes} minutes in the future.",
                new Dictionary<string, object?> { ["field"] = field.Key, ["issuedAt"] = p.IssuedAt, ["now"] = now });
        }
    }

    /// <summary>The device clock tolerance of a person-supplied time (the closeout and addendum rule, 2 minutes).</summary>
    private const int AnchorToleranceMinutes = 2;

    /// <summary>"Hot work ended at" reads "hot work ended" (the anchor field's label without a trailing "at", lower-case first letter).</summary>
    private static string AnchorWords(string label)
    {
        var t = label.Trim();
        if (t.EndsWith(" at", StringComparison.OrdinalIgnoreCase)) t = t[..^3];
        return t.Length == 0 ? t : char.ToLowerInvariant(t[0]) + t[1..];
    }

    /// <summary>The anchor's instant: its first entry (write-once), else one given in the cancel body.</summary>
    private async Task<DateTimeOffset?> AnchorOfAsync(Guid permitId, string anchorField, IReadOnlyList<AddPermitEntry> entries, CancellationToken ct)
    {
        var stored = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == permitId && e.FieldKey == anchorField).OrderBy(e => e.EntrySeq)
            .Select(e => e.Value).FirstOrDefaultAsync(ct);
        var text = stored is not null ? PermitR12Rules.Text(JsonNode.Parse(stored))
            : entries.Where(e => WorkOrderService.Clean(e.FieldKey) == anchorField).Select(e => PermitR12Rules.Text(e.Value)).FirstOrDefault();
        return PermitR12Rules.TryDateTime(text, out var at) ? at : null;
    }

    /// <summary>Writes one permit's cancel: the status move (cancelled_at the database clock), its audit rows and its retention stamp.</summary>
    private async Task ApplyCancelAsync(Cancelling c, Guid site, DateTimeOffset at, Guid? parentId, CancellationToken ct)
    {
        var p = c.Permit;
        p.Status = SignatureValues.PermitCancelled;
        p.CancelledAt = at;
        p.CancelledBy = Me;
        p.CancelReason = c.Reason;
        p.CancelAuthorityBasis = c.Basis;
        p.CancelOverrideReason = c.Override;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SignatureEvents.PermitCancelled, SignatureEntityTypes.Permit, p.Id, new { status = c.From },
            new
            {
                work_order_id = p.WorkOrderId, subject_kind = p.SubjectKind, subject_id = p.SubjectId, permit_name = c.Template?.Name, permit_number = p.PermitNumber, status = p.Status,
                cancelled_at = at, early = c.Early, cancel_authority_basis = c.Basis, parent_permit_id = parentId, expired_at = p.ExpiredAt,
            }, c.Reason, SiteId: site), ct);
        if (c.Early)
        {
            await audit.WriteAsync(new AuditEntry(PermitR5Events.CancelledEarly, SignatureEntityTypes.Permit, p.Id, new { status = c.From },
                new { permit_number = p.PermitNumber, issued_at = p.IssuedAt, minimum_wait_minutes = c.Version?.MinWaitMinutes, cancelled_at = at }, c.Reason, SiteId: site), ct);
        }

        if (c.Basis == PermitR12Values.BasisAdminister)
        {
            await audit.WriteAsync(new AuditEntry(PermitR12Events.CancelAuthorityOverride, SignatureEntityTypes.Permit, p.Id, null,
                new { permit_id = p.Id, permit_number = p.PermitNumber, cancel_signer_role = c.Version?.CancelSignerRole, cancelled_at = at }, c.Override, SiteId: site), ct);
        }

        await StampRetentionAsync(p, c.Version, c.Template, site, at, ct);
        await ProgramReviewLinkAsync(p, c.Version, site, ct);
    }

    /// <summary>
    /// F527 / S34 (RS retention), Run 12 R2c ruling F683 (replaces the rejected F674): at the cancelled event a permit of a PACK template is
    /// stamped by that template's own record type (<see cref="PermitRetentionTypes.Code"/>, registered by the permit_templates handler) with
    /// its pack_default policy in force on the cancel's site-local day (else its latest version), retain-until = that day + the longer of the
    /// policy period and the version's own period (the floor is never lowered). A permit of an organization's own template keeps its generic
    /// record type (work_order_permit with an order, subject_permit without one) and that type's policy in force with the longest period as
    /// the floor, the version period winning when longer. The system NEVER creates a policy row (no org_override, F683). A version without a
    /// period stamps nothing (D32: no period is invented); neither does a type without a policy.
    /// </summary>
    private async Task StampRetentionAsync(WorkOrderPermit p, PermitTemplateVersion? v, PermitTemplate? template, Guid site, DateTimeOffset at, CancellationToken ct)
    {
        if (v is null || (v.RetentionMonths is null && v.RetentionDays is null)) return;
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var day = await R5Reads.LocalDateAsync(db, site, at, ct);
        var (value, unit) = v.RetentionMonths is { } m ? (m, "month") : (v.RetentionDays!.Value, "day");
        var versionUntil = Until(day, value, unit);
        RecordType? type = null;
        if (template?.PackId is { } packId && template.PackTemplateCode is { } templateCode
            && await db.Set<Pack>().AsNoTracking().Where(x => x.Id == packId).Select(x => x.Code).SingleOrDefaultAsync(ct) is { } packCode)
        {
            var code = PermitRetentionTypes.Code(packCode, templateCode);
            type = await db.Set<RecordType>().AsNoTracking().SingleOrDefaultAsync(t => t.Code == code, ct);
        }

        (RetentionPolicy Policy, DateOnly Until)? chosen;
        var acknowledgedShorter = false;
        if (type is not null)
        {
            var defaults = await db.Set<RetentionPolicy>().AsNoTracking().Where(x => x.RecordTypeId == type.Id && x.OrgId == null && x.Scope == "pack_default")
                .OrderByDescending(x => x.Version).ToListAsync(ct);
            var policy = defaults.FirstOrDefault(x => x.EffectiveFrom <= day && (x.EffectiveTo == null || x.EffectiveTo > day)) ?? defaults.FirstOrDefault();
            chosen = policy is null ? null : (policy, Until(day, policy.PeriodValue, policy.PeriodUnit));
            // Run 12 R6 (SAF-68 AC2/AC3, S23, F913): the organization's approved override in force on the cancel day applies too, the longest
            // winning; an override shorter than the source floor applies only through an acknowledgment applied on or before the day (it
            // replaces that floor, later cancellations only); the stamps already written are never shortened (monotonic trigger)
            var typeId = type.Id;
            var overrides = await db.Set<RetentionPolicy>().AsNoTracking()
                .Where(x => x.RecordTypeId == typeId && x.OrgId == org && x.Scope == "org_override" && x.EffectiveFrom <= day && (x.EffectiveTo == null || x.EffectiveTo > day))
                .OrderByDescending(x => x.Version).ToListAsync(ct);
            if (overrides.FirstOrDefault() is { } own)
            {
                // the acknowledgment replaces the floor it acknowledged only: a newer pack floor version (a raised floor) applies again
                var floorId = policy?.Id;
                var acknowledged = await db.Set<RetentionAcknowledgment>().AsNoTracking()
                    .AnyAsync(a => a.RecordTypeId == typeId && a.PolicyId == own.Id && a.Status == "applied" && a.EffectiveFrom <= day
                                   && (floorId == null || a.FloorPolicyId == floorId), ct);
                var ownUntil = Until(day, own.PeriodValue, own.PeriodUnit);
                if (acknowledged)
                {
                    chosen = (own, ownUntil);
                    acknowledgedShorter = true;
                }
                else if (chosen is not { } floor || ownUntil > floor.Until)
                {
                    chosen = (own, ownUntil);
                }
            }
        }
        else
        {
            var generic = p.WorkOrderId is null ? Run12PermitValues.SubjectPermitRecordType : R5Values.SubjectWorkOrderPermit;
            type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Code == generic, ct);
            var typeId = type.Id;
            var policies = await db.Set<RetentionPolicy>().AsNoTracking()
                .Where(x => x.RecordTypeId == typeId && x.EffectiveFrom <= day && (x.EffectiveTo == null || x.EffectiveTo > day)).ToListAsync(ct);
            chosen = policies.Where(x => x.OrgId == null || x.OrgId == org).GroupBy(x => (x.Scope, x.OrgId)).Select(g => g.OrderByDescending(x => x.Version).First())
                .Select(x => (Policy: x, Until: Until(day, x.PeriodValue, x.PeriodUnit))).OrderByDescending(x => x.Until).Cast<(RetentionPolicy, DateOnly)?>().FirstOrDefault();
        }

        if (chosen is not { } c)
        {
            log.LogWarning("Permit {PermitId} cancelled without a retention policy for its record type {RecordType}; not stamped", p.Id, type.Code);
            return;
        }

        var until = acknowledgedShorter || c.Until >= versionUntil ? c.Until : versionUntil; // Run 12 R6: an acknowledged shorter setting replaces the version floor
        var existing = await db.Set<RetentionStamp>().SingleOrDefaultAsync(s => s.RecordTypeId == type.Id && s.RecordId == p.Id, ct);
        if (existing is null)
        {
            db.Add(new RetentionStamp
            {
                OrgId = org, Id = Ids.New(), RecordTypeId = type.Id, RecordId = p.Id, TriggerOccurredAt = at, PolicyId = c.Policy.Id, PolicyVersion = c.Policy.Version, RetainUntil = until,
                StampedAt = at,
            });
        }
        else if (until > existing.RetainUntil)
        {
            existing.RetainUntil = until;
            existing.PolicyId = c.Policy.Id;
            existing.PolicyVersion = c.Policy.Version;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Run 12 R2c (SAF-49, S18, F544; ruling F684, S27): a permit of a template with program_review_months cancelled with problems noted is
    /// linked (pack_record_link kind permit, records.packlink.added) by the canceller's transaction to the OPEN permit_program_review record of
    /// its site (the oldest when several are open). The system never creates a regulated record: with none open nothing is written and the
    /// permit shows on the review list as needing review.
    /// </summary>
    private async Task ProgramReviewLinkAsync(WorkOrderPermit p, PermitTemplateVersion? v, Guid site, CancellationToken ct)
    {
        if (v?.ProgramReviewMonths is null) return;
        if (!await db.Set<PermitFieldEntry>().AsNoTracking().AnyAsync(e => e.WorkOrderPermitId == p.Id && e.FieldKey == PermitR2cValues.ProblemsField, ct)) return;
        var review = await (from r in db.Set<PackRecord>().AsNoTracking()
                            join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                            where t.Code == PermitR2cValues.ReviewRecordType && r.SiteId == site && r.ClosedAt == null
                            orderby r.CreatedAt, r.Id
                            select new { r.Id, t.Code }).FirstOrDefaultAsync(ct);
        if (review is null) return; // F684: nothing is created; the review list shows the permit as needing review
        if (await db.Set<PackRecordLink>().AsNoTracking().AnyAsync(l => l.PackRecordId == review.Id && l.LinkKind == Run12SafetyValues.LinkPermit && l.TargetId == p.Id && l.EndedAt == null, ct))
            return;
        var link = new PackRecordLink { Id = Ids.New(), PackRecordId = review.Id, LinkKind = Run12SafetyValues.LinkPermit, TargetId = p.Id };
        db.Add(link);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Retention.Contracts.PackRecordR12Events.LinkAdded, Wrenchwell.Modules.Retention.Contracts.PackRecordR12EntityTypes.Link,
            link.Id, null,
            new
            {
                pack_record_id = review.Id, record_type = review.Code, link_kind = Run12SafetyValues.LinkPermit, target_id = p.Id, target_revision_no = (int?)null, role = (string?)null,
                source = "permit_cancel", permit_number = p.PermitNumber,
            }, null, SiteId: site), ct);
        log.LogInformation("Permit {PermitId} cancelled with problems linked to program review record {RecordId}", p.Id, review.Id);
    }

    private static DateOnly Until(DateOnly from, int value, string unit) => unit switch
    {
        "day" => from.AddDays(value),
        "year" => from.AddYears(value),
        _ => from.AddMonths(value),
    };

    // ------------------------------------------------------------------------------------------------ cancel preview, print, label (spec 3.3; SAF-48 AC5)

    /// <summary>GET /permits/{id}/cancel-preview: the open depends_on children (number, status, end), the at-cancel fields and the minimum-wait state.</summary>
    public async Task<PermitCancelPreview> CancelPreviewAsync(Guid id, CancellationToken ct = default)
    {
        var (p, site) = await VisibleAsync(id, track: false, ct);
        var version = await VersionAsync(p, ct);
        var children = await ChildViewsAsync(await VisibleChildrenAsync(await OpenChildrenAsync(p.Id, ct), ct), ct); // Run 12 Gate 4 (CSE-33): seen children only
        var fields = PermitRules.Fields(version);
        var atCancel = fields.Where(f => f.PostSign == true).ToList();
        PermitMinimumWaitView wait = new(PermitMinimumWait.None, null, null, version?.AnchorField);
        if (version is not null && p.Status == SignatureValues.PermitCurrent)
        {
            var anchor = version.AnchorField is { } af ? await AnchorOfAsync(p.Id, af, [], ct) : null;
            var w = PermitR12Rules.MinimumWait(PermitRules.Condition(version), PermitRules.ParseValues(p.FieldValues), version.AnchorField, anchor, version.MinWaitMinutes, p.IssuedAt,
                await NowAsync(ct));
            var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site).Select(s => s.TimeZone).SingleAsync(ct);
            wait = new PermitMinimumWaitView(w.Outcome, w.EarliestCloseAt, w.EarliestCloseAt is { } e ? PermitRules.LocalTimeText(e, zone) : null, version.AnchorField);
        }

        var overrideNeeded = version?.CancelSignerRole is { } role && !await HoldsRoleAsync(db, actor.ActorId, role, site, ct);
        return new PermitCancelPreview(p.Id, p.Status, children, atCancel, wait, overrideNeeded);
    }

    /// <summary>GET /permits/{id}/print: the print model (every field with its value, the entries, the signatures, times at the site with the zone, QR target); audited workorders.permit.printed per print.</summary>
    public async Task<PermitPrintView> PrintAsync(Guid id, CancellationToken ct = default)
    {
        var (p, site) = await VisibleAsync(id, track: false, ct);
        var template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == p.PermitTemplateId, ct);
        var version = await VersionAsync(p, ct);
        var zone = await db.Set<Site>().AsNoTracking().Where(s => s.Id == site).Select(s => s.TimeZone).SingleAsync(ct);
        string? Local(DateTimeOffset? t) => t is { } x ? Wrenchwell.Modules.Work.Contracts.ClockInstantMath.FormatLocal(x, zone) + " (" + PermitRules.LocalTimeText(x, zone) + ")" : null;
        var values = PermitRules.ParseValues(p.FieldValues);
        var fields = PermitRules.Fields(version).Where(f => f.PostSign != true).Select(f => new PermitPrintField(f.Key ?? string.Empty, f.Label ?? string.Empty, PermitR12Rules.Text(values?[f.Key!])))
            .ToList();
        var entries = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == p.Id).OrderBy(e => e.FieldKey).ThenBy(e => e.EntrySeq).ToListAsync(ct);
        var names = await NamesAsync([.. entries.Select(e => e.EnteredBy)], ct);
        var sigs = await db.Set<RecordSignature>().AsNoTracking().Where(r => r.WorkOrderPermitId == p.Id).OrderBy(r => r.SlotNo).ToListAsync(ct);
        var slots = PermitRules.Slots(version);
        var signatures = sigs.Select(s => new PermitPrintSignature(s.SlotNo ?? 0, slots.FirstOrDefault(x => x.SlotNo == s.SlotNo)?.Meaning ?? string.Empty, s.SignerNamePrinted, s.SignedAt,
            Local(s.SignedAt))).ToList();
        var model = new PermitPrintView(p.Id, template?.Name ?? string.Empty, version?.VersionNo, p.PermitNumber, p.Status, version?.HardStop ?? template?.LegallyRequired ?? true, null,
            fields, [.. entries.Select(e => EntryView(e, names))], signatures, Local(p.IssuedAt), Local(p.ExpiresAt), Local(p.CancelledAt), p.CancelReason, $"/permits/{p.Id:D}");
        await audit.WriteAsync(new AuditEntry(PermitR12Events.Printed, SignatureEntityTypes.Permit, p.Id, null,
            new { permit_id = p.Id, permit_number = p.PermitNumber, status = p.Status, printed_by = actor.ActorId }, SiteId: site), ct);
        return model;
    }

    /// <summary>GET /labels/permits/{id}: the permit's QR label (an SVG of the QR code of /permits/{id}); the same 404 outside the caller's sites.</summary>
    public async Task<string> LabelAsync(Guid id, CancellationToken ct = default)
    {
        var (p, _) = await VisibleAsync(id, track: false, ct);
        return codes.QrSvg($"/permits/{p.Id:D}");
    }

    private async Task<List<WorkOrderPermit>> OpenChildrenAsync(Guid permitId, CancellationToken ct)
    {
        var ids = await db.Set<PermitLink>().AsNoTracking()
            .Where(l => l.PermitId == permitId && l.LinkKind == PermitR12Values.DependsOn && l.EndedAt == null && l.TargetPermitId != null)
            .Select(l => l.TargetPermitId!.Value).ToListAsync(ct);
        return ids.Count == 0 ? [] : await db.Set<WorkOrderPermit>().AsNoTracking().Where(x => ids.Contains(x.Id) && x.Status != SignatureValues.PermitCancelled).ToListAsync(ct);
    }

    /// <summary>Run 12 Gate 4 (CSE-33): the children at sites the caller can see (work_orders.view at the child's own site).</summary>
    private async Task<List<WorkOrderPermit>> VisibleChildrenAsync(IReadOnlyCollection<WorkOrderPermit> children, CancellationToken ct)
    {
        if (children.Count == 0) return [];
        var visible = await PermitSiteVisibility.VisibleIdsAsync(db, access, children, ct);
        return [.. children.Where(c => visible.Contains(c.Id))];
    }

    private async Task<List<PermitChildView>> ChildViewsAsync(IReadOnlyCollection<WorkOrderPermit> children, CancellationToken ct)
    {
        var templateIds = children.Select(c => c.PermitTemplateId).Distinct().ToList();
        var names = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return [.. children.OrderBy(c => c.PermitNumber).Select(c => new PermitChildView(c.Id, c.PermitNumber, c.Status, c.ExpiresAt, names.GetValueOrDefault(c.PermitTemplateId) ?? string.Empty))];
    }

    // ------------------------------------------------------------------------------------------------ links (D15; SAF-51)

    /// <summary>POST /permits/{id}/links: the permit counts for a work order (or another permit) while the link is open; audited workorders.permit.linked.</summary>
    /// <remarks>Run 12 R2 (SAF-51): a depends_on link (this permit is the parent, the target the child) that would make a permit its own ancestor is 422 permit_link_cycle.</remarks>
    public async Task<PermitLinkView> LinkAsync(Guid id, AddPermitLink req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (p, site) = await VisibleAsync(id, track: false, ct);
        await RegulatedActorGuardAsync(id, "link", ct); // Run 12 Gate 4 (CSE-22, F1064): a person only (visibility first)
        await EnsureRightsAsync(site, ct);
        var kind = WorkOrderService.Clean(req.TargetKind);
        if (kind is not (R5Values.LinkWorkOrder or R5Values.LinkPermit)) throw new ValidationException("targetKind", "Choose work_order or permit.");
        if (req.TargetId is not { } target) throw new ValidationException("targetId", "Choose what the permit is linked to.");
        var linkKind = WorkOrderService.Clean(req.LinkKind) ?? "covers";
        if (!System.Text.RegularExpressions.Regex.IsMatch(linkKind, "^[a-z][a-z0-9_]{0,39}$")) throw new ValidationException("linkKind", "Use a lower-case link kind.");
        if (kind == R5Values.LinkWorkOrder)
        {
            var w = await db.Set<WorkOrder>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == target, ct) ?? throw new NotFoundException("Link target");
            await access.EnsureVisibleAsync(Areas.WorkOrders, w.SiteId, "Link target", ct);
            // Run 12 Gate 4 (CSE-22): a permit counts toward an order only when linked by someone who may change permits at the order's site
            await EnsureRightsAsync(w.SiteId, ct);
            if (S.IsSealed(w.Status)) throw new CodedException(Conflict, WorkOrderCodes.Sealed, "This work order is closed; nothing is linked to it any more.");
        }
        else
        {
            if (target == p.Id) throw new ValidationException("targetId", "A permit is not linked to itself.");
            try
            {
                await VisibleAsync(target, track: false, ct);
            }
            catch (NotFoundException)
            {
                throw new NotFoundException("Link target");
            }

            if (linkKind == PermitR12Values.DependsOn)
            {
                // the open depends_on graph of the organization is read under one lock so two concurrent links cannot close a cycle together
                var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"permits:dependson:" + org}, 0))", ct);
                var edges = await db.Set<PermitLink>().AsNoTracking()
                    .Where(l => l.LinkKind == PermitR12Values.DependsOn && l.EndedAt == null && l.TargetPermitId != null)
                    .Select(l => new { l.PermitId, Target = l.TargetPermitId!.Value }).ToListAsync(ct);
                if (PermitR12Rules.CreatesCycle([.. edges.Select(e => new PermitDependency(e.PermitId, e.Target))], p.Id, target))
                    throw new CodedException(Unprocessable, PermitR12Codes.LinkCycle, "This link would make a permit depend on itself.", new Dictionary<string, object?> { ["field"] = "targetId" });
            }
        }

        var link = new PermitLink
        {
            Id = Ids.New(), PermitId = p.Id, TargetKind = kind, TargetWorkOrderId = kind == R5Values.LinkWorkOrder ? target : null,
            TargetPermitId = kind == R5Values.LinkPermit ? target : null, LinkKind = linkKind,
        };
        db.Add(link);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new CodedException(Conflict, PermitR5Codes.LinkExists, "The permit is already linked to it.");
        }

        await audit.WriteAsync(new AuditEntry(PermitR5Events.Linked, SignatureEntityTypes.Permit, p.Id, null,
            new { link_id = link.Id, target_kind = kind, target_id = target, link_kind = linkKind, permit_number = p.PermitNumber }, SiteId: site), ct);
        return LinkView(link);
    }

    /// <summary>POST /permits/{id}/links/{linkId}/end: the link stops counting; the row stays with who and when (audited workorders.permit.link_ended).</summary>
    public async Task<PermitLinkView> EndLinkAsync(Guid id, Guid linkId, CancellationToken ct = default)
    {
        var (p, site) = await VisibleAsync(id, track: false, ct);
        await RegulatedActorGuardAsync(id, "link_end", ct); // Run 12 Gate 4 (CSE-22, F1064)
        await EnsureRightsAsync(site, ct);
        var link = await db.Set<PermitLink>().SingleOrDefaultAsync(l => l.Id == linkId && l.PermitId == p.Id, ct) ?? throw new NotFoundException("Permit link");
        if (link.EndedAt is not null) throw new ConflictException("This link has already ended.");
        link.EndedAt = await NowAsync(ct); // Run 12 RF (r2 item 8, F735): a stored timestamp takes the database clock (K749)
        link.EndedBy = Me;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(PermitR5Events.LinkEnded, SignatureEntityTypes.Permit, p.Id, new { link_id = link.Id, ended_at = (DateTimeOffset?)null },
            new { link_id = link.Id, target_kind = link.TargetKind, target_id = link.TargetWorkOrderId ?? link.TargetPermitId, ended_at = link.EndedAt }, SiteId: site), ct);
        return LinkView(link);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The permit and its site; another organization's, outside the caller's sites (work_orders.view) and unknown answer the same 404.</summary>
    private async Task<(WorkOrderPermit Permit, Guid Site)> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<WorkOrderPermit>() : db.Set<WorkOrderPermit>().AsNoTracking();
        var p = await q.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException(Entity);
        var site = await SiteOfAsync(p, ct) ?? throw new NotFoundException(Entity);
        await access.EnsureVisibleAsync(Areas.WorkOrders, site, Entity, ct);
        return (p, site);
    }

    private async Task<Guid?> SiteOfAsync(WorkOrderPermit p, CancellationToken ct)
    {
        if (p.WorkOrderId is { } wid) return await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct);
        return p.SiteId;
    }

    /// <summary>The permit's row lock: signing, field changes, entries and cancels of one permit are serialized and decided on committed rows.</summary>
    private Task LockAsync(Guid id, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM app.work_order_permit WHERE id = {id} FOR UPDATE", ct);

    /// <summary>The site of a subject the caller can see (work_orders.view there, and the subject's own area); else the unknown-id 404.</summary>
    private async Task<Guid> SubjectSiteAsync(string kind, Guid subjectId, CancellationToken ct, bool visibleOnly = false)
    {
        var site = kind == R5Values.SubjectAsset ? await R5Reads.SiteOfAssetAsync(db, subjectId, ct) : await R5Reads.SiteOfLocationAsync(db, subjectId, ct);
        if (site is not { } s || !await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, s, ct)) throw NotFoundSubject(visibleOnly);
        return s;
    }

    private static Exception NotFoundSubject(bool statusRead) =>
        statusRead ? new NotFoundException(SubjectEntity) : new CodedException(NotFoundStatus, PermitR5Codes.SubjectNotFound, "The asset or location of the permit was not found.");

    /// <summary>F67 (as on a work order): the assignee (work_orders.execute) or the planner (work_orders.edit) at the permit's site.</summary>
    private async Task EnsureRightsAsync(Guid site, CancellationToken ct)
    {
        if (await access.HasForSiteAsync(Areas.WorkOrders, Actions.Execute, site, ct) || await access.HasForSiteAsync(Areas.WorkOrders, Actions.Edit, site, ct)) return;
        throw new ForbiddenException("You cannot enter or change permits at this site.");
    }

    private async Task EnsureOrderOpenAsync(WorkOrderPermit p, CancellationToken ct)
    {
        if (p.WorkOrderId is not { } wid) return;
        var status = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == wid).Select(w => w.Status).SingleAsync(ct);
        if (S.IsSealed(status)) throw new CodedException(Conflict, WorkOrderCodes.Sealed, "This work order is closed; its permits no longer change.");
    }

    private Task<PermitTemplateVersion?> VersionAsync(WorkOrderPermit p, CancellationToken ct) =>
        p.PermitTemplateVersionId is { } vid ? db.Set<PermitTemplateVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == vid, ct) : Task.FromResult<PermitTemplateVersion?>(null);

    private static PermitLinkView LinkView(PermitLink l) => new(l.Id, l.TargetKind, (l.TargetWorkOrderId ?? l.TargetPermitId)!.Value, l.LinkKind, l.CreatedAt, l.EndedAt);

    private async Task<PermitDetailView> DetailAsync(WorkOrderPermit p, Guid site, CancellationToken ct)
    {
        var now = await NowAsync(ct); // Run 9 Gate 4 H4 (K749): "current" by the database clock
        var template = await db.Set<PermitTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == p.PermitTemplateId, ct);
        var version = await VersionAsync(p, ct);
        var sigs = await db.Set<RecordSignature>().AsNoTracking().Where(r => r.WorkOrderPermitId == p.Id).ToListAsync(ct);
        var links = await db.Set<PermitLink>().AsNoTracking().Where(l => l.PermitId == p.Id).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var slots = PermitRules.Slots(version).Select(s =>
        {
            var sig = sigs.FirstOrDefault(r => r.SlotNo == s.SlotNo);
            return new PermitSlotStateView(s.SlotNo ?? 0, s.Meaning ?? string.Empty, s.SignerRole, s.Required == true, sig?.SignerUserId, sig?.SignerNamePrinted, sig?.SignedAt, sig?.Id);
        }).ToList();
        var entries = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => e.WorkOrderPermitId == p.Id).OrderBy(e => e.FieldKey).ThenBy(e => e.EntrySeq).ToListAsync(ct);
        var names = await NamesAsync([.. entries.Select(e => e.EnteredBy)], ct);
        var children = await ChildViewsAsync(await VisibleChildrenAsync(await OpenChildrenAsync(p.Id, ct), ct), ct); // Run 12 Gate 4 (CSE-33)
        return new PermitDetailView(p.Id, p.Status, PermitRules.IsCurrent(p, now), p.PermitTemplateId, template?.Name ?? string.Empty, p.PermitTemplateVersionId, version?.VersionNo,
            version?.MaxDurationMinutes, version?.MinWaitMinutes, version?.EarlyClose, PermitRules.Fields(version), PermitRules.Slots(version), slots,
            PermitRules.ParseValues(p.FieldValues), p.PermitNumber, p.IssuedAt, p.ExpiresAt, p.ExpiredAt, p.CancelledAt, p.CancelReason, p.WorkOrderId, p.SubjectKind, p.SubjectId,
            site, version?.HardStop ?? template?.LegallyRequired ?? true, p.EnteredBy, [.. links.Select(LinkView)], p.RowVersion, p.RequestedDurationMinutes, p.DurationSetBy,
            [.. entries.Select(e => EntryView(e, names))], children, p.CancelAuthorityBasis, template?.PackTemplateCode);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// R5-FIX R5-4: which permits the caller may SEE (work_orders.view at the permit's own site: its work order's site, or its subject's site for a
/// permit without an order). Display only (GET /permits/status and the safety panel's permit list); the start gate's input is never filtered,
/// so a current permit at a site the caller cannot see still satisfies the gate. Set-based: one read of the orders' sites.
/// </summary>
internal static class PermitSiteVisibility
{
    public static async Task<HashSet<Guid>> VisibleIdsAsync(AppDbContext db, WorkAccess access, IReadOnlyCollection<WorkOrderPermit> permits, CancellationToken ct)
    {
        var sites = await access.SitesAsync(Areas.WorkOrders, Actions.View, ct);
        if (sites is null) return [.. permits.Select(p => p.Id)];
        var orderIds = permits.Where(p => p.WorkOrderId != null).Select(p => p.WorkOrderId!.Value).Distinct().ToList();
        var orderSites = orderIds.Count == 0
            ? []
            : await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).Select(w => new { w.Id, w.SiteId }).ToDictionaryAsync(w => w.Id, w => w.SiteId, ct);
        var allowed = sites.ToHashSet();
        return [.. permits.Where(p => (p.WorkOrderId is { } wid ? orderSites.TryGetValue(wid, out var s) ? s : (Guid?)null : p.SiteId) is { } site && allowed.Contains(site))
            .Select(p => p.Id)];
    }
}

/// <summary>
/// Run 9 R5 PermitReminderJobs work (PEN-34-AC4, T4): for each current permit of a version with reminder lead times, the lead times whose
/// moment (expiry minus the lead) has come and whose expiry has not passed are claimed once in app.reminder_log (item type work_order_permit,
/// threshold = the lead minutes, the claim before the send). R5-FIX R5-7: one notice per permit per sweep, for the smallest lead due (one
/// work_order_permit_expiring notice to the person who added the permit and one workorders.permit.reminder_sent row); the larger leads due are
/// claimed silently (state suppressed: covered by the later reminder) so they never notify later. Repeated runs and two workers send each lead once.
/// </summary>
public sealed class PermitReminders(AppDbContext db, IAuditWriter audit, INotifier notifier, WorkOrderNotices notices, ILogger<PermitReminders> log)
{
    public const string ItemType = R5Values.SubjectWorkOrderPermit;

    public async Task<int> SweepAsync(CancellationToken ct = default)
    {
        var org = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var now = await DbClock.NowAsync(db, ct); // Run 9 Gate 4 H4 (K749): a lead is due by the database clock, the clock of expires_at (one read per sweep)
        var rows = await (from p in db.Set<WorkOrderPermit>().AsNoTracking()
                          join v in db.Set<PermitTemplateVersion>().AsNoTracking() on p.PermitTemplateVersionId equals v.Id
                          join t in db.Set<PermitTemplate>().AsNoTracking() on p.PermitTemplateId equals t.Id
                          join w0 in db.Set<WorkOrder>().AsNoTracking() on p.WorkOrderId equals w0.Id into orders
                          from w in orders.DefaultIfEmpty()
                          where p.Status == SignatureValues.PermitCurrent && p.ExpiresAt > now && v.ReminderLeadMinutes.Length > 0
                          select new { p.Id, p.ExpiresAt, p.EnteredBy, p.PermitNumber, Site = w != null ? (Guid?)w.SiteId : p.SiteId, v.ReminderLeadMinutes, t.Name }).ToListAsync(ct);
        var due = rows.Where(r => r.Site is not null && r.EnteredBy != SystemActor.Id)
            .Select(r => (Row: r, Leads: r.ReminderLeadMinutes.Where(l => now >= r.ExpiresAt!.Value.AddMinutes(-l)).Distinct().OrderBy(l => l).ToList()))
            .Where(x => x.Leads.Count > 0).ToList();
        if (due.Count == 0) return 0;
        var todays = await R5Reads.LocalDatesAsync(db, [.. due.Select(x => x.Row.Site!.Value)], now, ct);
        var sent = 0;
        foreach (var (r, leads) in due)
        {
            var site = r.Site!.Value;
            var expires = r.ExpiresAt!.Value;
            var dueDate = await R5Reads.LocalDateAsync(db, site, expires, ct);
            var today = todays[site];
            for (var i = 0; i < leads.Count; i++)
            {
                var lead = leads[i];
                var threshold = lead.ToString(CultureInfo.InvariantCulture);
                var id = Ids.New();
                var me = SystemActor.Id;
                var claimed = await db.Database.SqlQuery<Guid>($"""
                    INSERT INTO app.reminder_log (org_id, id, item_type, item_id, threshold, due_local_date, recipient_user_id, site_id, local_day, channel, claimed_at, created_by, updated_by)
                    VALUES ({org}, {id}, {ItemType}, {r.Id}, {threshold}, {dueDate}, {r.EnteredBy}, {site}, {today}, 'immediate', {now}, {me}, {me})
                    ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING
                    RETURNING id AS "Value"
                    """).ToListAsync(ct);
                if (claimed.Count == 0) continue;
                var row = await db.Set<ReminderLog>().SingleAsync(x => x.Id == claimed[0], ct);
                if (i > 0)
                {
                    // a larger lead due at the same sweep: covered by the smaller lead's reminder, claimed without a notice
                    row.State = "suppressed";
                    await db.SaveChangesAsync(ct);
                    continue;
                }

                var local = await R5Reads.LocalTimeAsync(db, site, expires, ct);
                // Run 12 R2c (SAF-53 AC3, S17k): the lead reminder goes to the enterer, the slot 1 signer and the site's Supervisor role holders
                // (one claim per permit and lead; each person once)
                var to = new List<Guid> { r.EnteredBy };
                if (await db.Set<RecordSignature>().AsNoTracking().Where(x => x.WorkOrderPermitId == r.Id && x.SlotNo == 1).Select(x => (Guid?)x.SignerUserId)
                        .FirstOrDefaultAsync(ct) is { } signer) to.Add(signer);
                to.AddRange(await notices.SupervisorsAsync(site, ct));
                var result = await notifier.NotifyAsync(new NotifyRequest(PermitR5NoticeTypes.Expiring, [.. to.Where(u => u != SystemActor.Id).Distinct()],
                    new Dictionary<string, string> { ["permit"] = r.Name, ["number"] = r.PermitNumber ?? string.Empty, ["time"] = local },
                    SignatureEntityTypes.Permit, r.Id, $"{PermitR5NoticeTypes.Expiring}:{r.Id:N}:{threshold}"), ct);
                var notice = result.Recipients.FirstOrDefault(x => x.UserId == r.EnteredBy) ?? result.Recipients.FirstOrDefault();
                row.State = notice is null ? "suppressed" : "sent";
                row.SentAt = notice is null ? null : now;
                row.NotificationId = notice?.NotificationId;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(PermitR5Events.ReminderSent, SignatureEntityTypes.Permit, r.Id, null,
                    new
                    {
                        lead_minutes = lead, expires_at = expires, recipient_user_id = r.EnteredBy, notified = notice is not null, permit_number = r.PermitNumber,
                        recipients = result.Recipients.Count,
                    }, SiteId: site), ct);
                sent++;
            }
        }

        if (sent > 0) log.LogInformation("Permit reminders: {Count} sent", sent);
        return sent;
    }
}
