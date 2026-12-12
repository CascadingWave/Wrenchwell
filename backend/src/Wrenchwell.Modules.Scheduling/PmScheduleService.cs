using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Scheduling.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Scheduling.Contracts.PmStates;

namespace Wrenchwell.Modules.Scheduling;

/// <summary>
/// PM schedules (Run 4 R2; PMS-01, 02, 03, 07, 09, 13, 14, 15; Functional Spec PM v1 sections 4 to 7; state tables 6.1 PM schedule, 6.2 instance,
/// 6.4 change proposal). Area scheduling, site-scoped: a PM is visible to a holder of scheduling.view at ANY of its target sites; a change
/// needs the verb at EVERY target site; another organization's PM or one outside every caller site answers 404. Protected attributes of a
/// regulated PM change only through an approved proposal (a different person with scheduling.approve). Every transition writes its
/// SchedulingEvents audit event in the request's transaction. Generation (cycles and orders) is the R3 worker; activation creates the
/// instances and their next due computed with <see cref="PmCalendar"/> in each site's zone.
/// </summary>
public sealed partial class PmScheduleService(
    AppDbContext db, IAuditWriter audit, IActorContext actor, IAccessEvaluator access, RuleLookup rules, INumberingService numbering, IClock clock,
    IPmOrderPort orders, INotifier notifier, IPmPartsEvents parts, PmCycleCauseScope causes, ILogger<PmScheduleService> log,
    Wrenchwell.Modules.Files.Contracts.IFileService files, Wrenchwell.Modules.Operations.Contracts.ITenantLimits limits) : IPmScheduleService, IPmImportExport
{
    private const string Entity = "PM schedule";
    private const string ProposalEntity = "PM change";
    private const int NameMin = 3;
    private const int NameMax = 200;
    private const int DescriptionMax = 4000;
    private const int ReasonMax = 1000;
    private const int CitationMax = 500;
    private const int RevisionMax = 100;
    private const int LeadMax = 365;
    private const int TargetsMax = 500;
    private const int TriggersMax = 10;
    private const string RetirePrefix = "Retire:";
    private const string NumberSequence = "pm_schedule";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private Guid Me => actor.ActorId;

    // ================================================================================================ read

    public async Task<IReadOnlyList<PmScheduleSummary>> ListAsync(string? state, string? q, bool? regulated = null, CancellationToken ct = default)
    {
        var sites = await SitesAsync(Actions.View, ct);
        var pms = db.Set<PmSchedule>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(state) && state != PmStates.AnyState) pms = pms.Where(p => p.State == state); // R4: state=all means every state, as on the export
        if (regulated is { } reg) pms = pms.Where(p => p.Regulated == reg);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var t = q.Trim().ToLower();
            pms = pms.Where(p => p.Name.ToLower().Contains(t) || p.Number.ToLower().Contains(t));
        }

        var rows = await pms.OrderBy(p => p.Number).ToListAsync(ct);
        var ids = rows.Select(r => r.Id).ToList();
        var targets = await db.Set<PmTarget>().AsNoTracking().Where(t => ids.Contains(t.PmScheduleId) && t.RemovedAt == null).ToListAsync(ct);
        var triggers = await db.Set<PmTrigger>().AsNoTracking().Where(t => ids.Contains(t.PmScheduleId) && t.Active).ToListAsync(ct);
        var instances = await db.Set<PmInstance>().AsNoTracking().Where(i => ids.Contains(i.PmScheduleId)).ToListAsync(ct);
        var result = new List<PmScheduleSummary>();
        foreach (var p in rows)
        {
            var mine = targets.Where(t => t.PmScheduleId == p.Id && InScope(sites, t.SiteId)).ToList();
            if (mine.Count == 0) continue; // visible only at one of its target sites
            var inst = instances.Where(i => i.PmScheduleId == p.Id && InScope(sites, i.SiteId) && i.State != PmInstanceStates.Retired).ToList();
            var next = inst.Where(i => i.EffectiveDueLocalDate != null).OrderBy(i => i.EffectiveDueLocalDate).FirstOrDefault();
            result.Add(new PmScheduleSummary(p.Id, p.Number, p.Name, p.State, p.Kind, p.Regulated, mine.Count,
                TriggerSummary(triggers.Where(t => t.PmScheduleId == p.Id).OrderBy(t => t.Sequence).ToList()), next?.NextDueLocalDate, next?.HardMaxDueLocalDate, next?.SiteTzId,
                inst.Sum(i => i.OpenOrderCount)));
        }

        return result;
    }

    public async Task<PmScheduleView> GetAsync(Guid id, CancellationToken ct = default) => await ViewAsync(await VisibleAsync(id, ct), ct);

    public async Task<IReadOnlyList<AssetPmItem>> ForAssetAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var site = await SiteOfLocationAsync(asset.LocationId, ct);
        if (site is null || !await HasAsync(Actions.View, site.Value, ct)) throw new NotFoundException("Asset");
        return await (from i in db.Set<PmInstance>().AsNoTracking()
                      join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                      where i.AssetId == assetId
                      orderby p.Number
                      select new AssetPmItem(p.Id, p.Number, p.Name, p.State, p.Regulated, i.Id, i.State, i.NextDueLocalDate, i.HardMaxDueLocalDate, i.SiteTzId)).ToListAsync(ct);
    }

    // ================================================================================================ PM1 create, PM2 edit

    public async Task<PmScheduleView> CreateAsync(CreatePmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        if (!Ids.IsVersion7(request.Id)) throw new ValidationException("id", "The id must be a version 7 UUID.");
        var input = request.Schedule ?? throw new ValidationException("schedule", "Enter the PM schedule.");
        var checkedInput = await ValidateAsync(input, null, ct);
        foreach (var site in checkedInput.Sites)
        {
            if (!await HasAsync(Actions.Create, site, ct)) throw new ForbiddenException("You cannot create PM schedules for every target site.");
        }

        await EnsureNameFreeAsync(checkedInput.Name, null, ct);
        var p = new PmSchedule { Id = request.Id, Number = await numbering.NextAsync(NumberSequence, null, ct), State = PS.Draft, Version = 1, CreatedActorKind = ActorKindOf() };
        Apply(p, checkedInput);
        db.Add(p);
        await db.SaveChangesAsync(ct);
        await WriteTargetsAsync(p, checkedInput.Targets, ct);
        await WriteStopsAsync(p, checkedInput.Stops, ct); // R5 (K82)
        var triggerEvents = await WriteTriggersAsync(p, checkedInput.Triggers, ct);
        await WritePartLinesAsync(p, checkedInput.Input.PartLines ?? [], ct);
        var today = await OrgTodayAsync(ct);
        db.Add(new PmScheduleVersion
        {
            Id = Ids.New(), PmScheduleId = p.Id, Version = 1, EffectiveDate = today, Snapshot = Snapshot(p, checkedInput).ToJsonString(), ProposedBy = Me, Reason = "Created",
        });
        await db.SaveChangesAsync(ct);
        // the created event carries the triggers; pmtrigger.* events record later changes only
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmCreated, SchedulingEntityTypes.PmSchedule, p.Id, null, Snapshot(p, checkedInput), null), ct);
        _ = triggerEvents;
        return await GetAsync(p.Id, ct);
    }

    public async Task<PmScheduleView> UpdateAsync(Guid id, UpdatePmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Edit, "You cannot edit this PM schedule at every one of its sites.", ct);
        if (p.State == PS.Retired) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        var input = await ValidateAsync(KeepAbsentBasis(request.Schedule ?? throw new ValidationException("schedule", "Enter the PM schedule."), p), p, ct); // R4b (F808)
        await EnsureOnSitesAsync(input.Sites, Actions.Edit, ct);
        var before = await CurrentInputAsync(p, ct);
        var changedProtected = ProtectedChanges(p, before, input);
        // Gate 4 CSE-R7-G4-03 (RS, a legal hard stop): making an Active or Suspended PM regulated sets its legal interval, so it needs the
        // same approved proposal as changing a regulated PM (a different person approves); a Draft is still set directly (PM3 at activation)
        if ((p.Regulated || changedProtected.Contains("regulated")) && p.State != PS.Draft && changedProtected.Count > 0)
        {
            throw new CodedException(409, SchedulingCodes.ProposalRequired,
                $"These attributes of a regulated PM change only through an approved proposal: {string.Join(", ", changedProtected)}.",
                new Dictionary<string, object?> { ["attributes"] = changedProtected });
        }

        await EnsureNameFreeAsync(input.Name, p.Id, ct);
        var old = Snapshot(p, before);
        Apply(p, input);
        // G4-A1: whoever changes a protected attribute of a Draft may not activate it when regulated (separation of duties, PM3)
        // G4 self-review CR-4 / CR-12, delta review CR-16 (K164, fail closed): on a draft every change except DraftCosmeticNames counts for the separation
        // of duties of activation, though only ProtectedNames need a proposal once active (CSE A11 stays listed)
        var editorChanges = p.State == PS.Draft ? AllChanges(before, input).Where(k => !DraftCosmeticNames.Contains(k)).ToList() : [];
        if (editorChanges.Count > 0 && !p.ProtectedEditors.Contains(Me)) p.ProtectedEditors = [.. p.ProtectedEditors, Me];
        await db.SaveChangesAsync(ct);
        await WriteTargetsAsync(p, input.Targets, ct);
        await WriteStopsAsync(p, input.Stops, ct); // R5 (K82)
        var triggerEvents = await WriteTriggersAsync(p, input.Triggers, ct);
        await WritePartLinesAsync(p, input.Input.PartLines ?? [], ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmEdited, SchedulingEntityTypes.PmSchedule, p.Id, old, Snapshot(p, input), Clean(request.Reason)), ct);
        foreach (var (name, tid, payload) in triggerEvents) await audit.WriteAsync(new AuditEntry(name, SchedulingEntityTypes.PmTrigger, tid, null, payload), ct);
        if (p.State is PS.Active or PS.Suspended) await RebaseInstancesAsync(p, "Edited", ct); // future cycles only (PMS-13 AC1)
        if (AllChanges(before, input).Count > 0) await ChangeNoticeAsync(p, $"edit:{p.Id:N}:{Ids.New():N}", ct); // K55
        return await GetAsync(p.Id, ct);
    }

    // ================================================================================================ PM3 activate

    public async Task<PmScheduleView> ActivateAsync(Guid id, ActivatePmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Edit, "You cannot activate this PM schedule at every one of its sites.", ct);
        if (p.State != PS.Draft) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        if (p.Regulated)
        {
            // PM3: a regulated PM is activated by a holder of scheduling.approve who is not its author (separation of duties, RS)
            await EnsureOnAllTargetSitesAsync(p.Id, Actions.Approve, "Activating a regulated PM needs scheduling.approve.", ct);
            if (p.CreatedBy == Me) throw new CodedException(403, SchedulingCodes.SeparationOfDuties, "A different person with approval rights must activate this regulated PM: you wrote it.");
            if (p.ProtectedEditors.Contains(Me))
            {
                throw new CodedException(403, SchedulingCodes.SeparationOfDuties, "A different person with approval rights must activate this regulated PM: you changed its protected attributes."); // G4-A1
            }
        }

        await ValidateAsync(await CurrentInputAsync(p, ct), p, ct);
        p.State = PS.Active;
        p.ActivatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmActivated, SchedulingEntityTypes.PmSchedule, p.Id, new { state = PS.Draft }, new { state = PS.Active, number = p.Number }), ct);
        await SyncInstancesAsync(p, ct);
        return await GetAsync(p.Id, ct);
    }

    // ================================================================================================ PM4-PM6, CP1-CP4 change control

    public async Task<PmProposalView> ProposeAsync(Guid id, ProposePmChange request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Edit, "You cannot propose changes to this PM schedule.", ct);
        if (p.State is not (PS.Active or PS.Suspended)) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why the PM changes.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (await db.Set<PmChangeProposal>().AnyAsync(x => x.PmScheduleId == p.Id && x.State == PmProposalStates.Proposed, ct))
        {
            throw new CodedException(409, SchedulingCodes.ProposalOpen, "A change to this PM is already waiting for approval.");
        }

        var input = await ValidateAsync(KeepAbsentBasis(request.Schedule ?? throw new ValidationException("schedule", "Enter the proposed PM schedule."), p), p, ct); // R4b (F808)
        await EnsureOnSitesAsync(input.Sites, Actions.Edit, ct);
        var before = await CurrentInputAsync(p, ct);
        var changed = AllChanges(before, input);
        var retire = reason.StartsWith(RetirePrefix, StringComparison.OrdinalIgnoreCase);
        if (changed.Count == 0 && !retire) throw new ValidationException("schedule", "The proposal changes nothing.");
        var x = new PmChangeProposal
        {
            Id = Ids.New(), PmScheduleId = p.Id, State = PmProposalStates.Proposed, BaseVersion = p.Version, ProposedBy = Me, Reason = reason, EffectiveDate = request.EffectiveDate,
            CurrentSnapshot = Snapshot(p, before).ToJsonString(), ProposedSnapshot = Snapshot(p, input, overrideInput: true).ToJsonString(),
            ChangedAttributes = retire ? ["retire", .. changed] : [.. changed],
            CreatedActorKind = ActorKindOf(), ImportBatchId = _importBatchId, // R4 (M049, K61, K65): provenance; 'import' while a batch commits
        };
        db.Add(x);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmVersionProposed, SchedulingEntityTypes.PmSchedule, p.Id, new { version = p.Version },
            new { proposal_id = x.Id, changed_attributes = x.ChangedAttributes, effective_date = x.EffectiveDate, retire }, reason), ct);
        return await ProposalAsync(x.Id, ct);
    }

    public async Task<IReadOnlyList<PmProposalView>> ProposalsAsync(string? state, CancellationToken ct = default)
    {
        var q = db.Set<PmChangeProposal>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(state)) q = q.Where(x => x.State == state);
        var rows = await q.OrderByDescending(x => x.ProposedAt).Take(500).ToListAsync(ct);
        var result = new List<PmProposalView>();
        var sites = await SitesAsync(Actions.View, ct);
        foreach (var x in rows)
        {
            if (!await VisibleToAsync(x.PmScheduleId, sites, ct)) continue;
            result.Add(await ProposalViewAsync(x, ct));
        }

        return result;
    }

    public async Task<PmProposalView> ProposalAsync(Guid proposalId, CancellationToken ct = default)
    {
        var x = await db.Set<PmChangeProposal>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == proposalId, ct) ?? throw new NotFoundException(ProposalEntity);
        await VisibleAsync(x.PmScheduleId, ct); // 404 outside the caller's sites
        return await ProposalViewAsync(x, ct);
    }

    public async Task<PmProposalView> DecideAsync(Guid proposalId, DecidePmChange request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        var x = await db.Set<PmChangeProposal>().SingleOrDefaultAsync(p => p.Id == proposalId, ct) ?? throw new NotFoundException(ProposalEntity);
        var p = await VisibleAsync(x.PmScheduleId, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Approve, "You cannot approve changes to this PM schedule.", ct);
        if (x.ProposedBy == Me) throw new CodedException(403, SchedulingCodes.SeparationOfDuties, "A different person must decide this change: you proposed it.");
        if (x.State != PmProposalStates.Proposed) throw new CodedException(409, SchedulingCodes.InvalidTransition, "This change was already decided or withdrawn.");
        if (request.Approve is not { } approve) throw new ValidationException("approve", "Choose approve or reject.");
        // F9 / review fix round 2 (G3): an APPROVE needs the approve verb at every site of the proposal, before anything changes (the same rule for
        // an import-made proposal, K61); a rejection keeps the all-target-sites check above, so a proposal no approver fully covers can still be refused
        if (approve) await EnsureApproveAtProposalSitesAsync(x, ct);
        var reason = Clean(request.Reason);
        if (!approve && reason is null) throw new ValidationException("reason", "Say why the change is rejected.");
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        // Run 7 CO-R7-16 (A10, RS): an approval applies exactly what the second person approved, never across a moved definition; reject still works
        PmScheduleInput? approvedInput = null;
        if (approve && !x.ChangedAttributes.Contains("retire")) approvedInput = await ApprovedInputAsync(p, x, ct);
        else if (approve && p.Version != x.BaseVersion) throw Stale();
        var now = clock.UtcNow;
        x.State = approve ? PmProposalStates.Approved : PmProposalStates.Rejected;
        x.DecidedBy = Me;
        x.DecidedAt = now;
        x.DecisionReason = reason;
        await db.SaveChangesAsync(ct);
        if (!approve)
        {
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmVersionRejected, SchedulingEntityTypes.PmSchedule, p.Id, new { proposal_id = x.Id },
                new { proposal_id = x.Id, state = x.State, withdrawn = false }, reason), ct);
            return await ProposalAsync(x.Id, ct);
        }

        if (x.ChangedAttributes.Contains("retire"))
        {
            // K33: an approved retire proposal unlocks PM9 for scheduling.administer; the definition itself is unchanged
            await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmVersionApproved, SchedulingEntityTypes.PmSchedule, p.Id, new { version = p.Version },
                new { proposal_id = x.Id, version = p.Version, retire_approved = true, approved_by = Me }, reason ?? x.Reason), ct);
            return await ProposalAsync(x.Id, ct);
        }

        var checkedInput = await ValidateAsync(approvedInput!, p, ct);
        var oldVersion = p.Version;
        Apply(p, checkedInput);
        p.Version = oldVersion + 1;
        await db.SaveChangesAsync(ct);
        await WriteTargetsAsync(p, checkedInput.Targets, ct);
        await WriteStopsAsync(p, checkedInput.Stops, ct); // R5 (K82)
        var triggerEvents = await WriteTriggersAsync(p, checkedInput.Triggers, ct);
        await WritePartLinesAsync(p, checkedInput.Input.PartLines ?? [], ct);
        var effective = x.EffectiveDate ?? await OrgTodayAsync(ct);
        db.Add(new PmScheduleVersion
        {
            Id = Ids.New(), PmScheduleId = p.Id, Version = p.Version, EffectiveDate = effective, Snapshot = Snapshot(p, checkedInput).ToJsonString(), ProposedBy = x.ProposedBy,
            ApprovedBy = Me, ApprovedAt = now, Reason = x.Reason,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmVersionApproved, SchedulingEntityTypes.PmSchedule, p.Id, new { version = oldVersion },
            new { proposal_id = x.Id, version = p.Version, effective_date = effective, changed_attributes = x.ChangedAttributes, approved_by = Me }, reason ?? x.Reason), ct);
        foreach (var (name, tid, payload) in triggerEvents) await audit.WriteAsync(new AuditEntry(name, SchedulingEntityTypes.PmTrigger, tid, null, payload), ct);
        if (p.State is PS.Active or PS.Suspended) await RebaseInstancesAsync(p, "Approved change", ct);
        await ChangeNoticeAsync(p, $"proposal:{x.Id:N}", ct); // K55
        return await ProposalAsync(x.Id, ct);
    }

    private static CodedException Stale(IReadOnlyList<string>? attributes = null) =>
        new(409, SchedulingCodes.ProposalStale, attributes is { Count: > 0 }
            ? $"The PM changed since this was proposed ({string.Join(", ", attributes)}); propose it again."
            : "The PM changed since this was proposed; propose it again.",
            attributes is { Count: > 0 } ? new Dictionary<string, object?> { ["attributes"] = attributes } : null);

    /// <summary>
    /// Run 7 CO-R7-16 (A10): the input an approval applies: the PM's current input overlaid with only the proposal's changed attributes. Refused
    /// 409 proposal_stale when the PM version moved since the proposal, or when an intervening edit changed an attribute the proposal also changes.
    /// </summary>
    private async Task<PmScheduleInput> ApprovedInputAsync(PmSchedule p, PmChangeProposal x, CancellationToken ct)
    {
        if (p.Version != x.BaseVersion) throw Stale();
        var current = await CurrentInputAsync(p, ct);
        var atProposal = JsonSerializer.Deserialize<PmScheduleInput>(JsonNode.Parse(x.CurrentSnapshot)!["input"]!.ToJsonString(), Json)!;
        var proposed = JsonSerializer.Deserialize<PmScheduleInput>(JsonNode.Parse(x.ProposedSnapshot)!["input"]!.ToJsonString(), Json)!;
        var moved = MovedSinceProposal(atProposal, current, x.ChangedAttributes);
        if (moved.Count > 0) throw Stale(moved);
        return OverlayChanged(current, proposed, x.ChangedAttributes);
    }

    public async Task<PmProposalView> WithdrawAsync(Guid proposalId, CancellationToken ct = default)
    {
        var x = await db.Set<PmChangeProposal>().SingleOrDefaultAsync(p => p.Id == proposalId, ct) ?? throw new NotFoundException(ProposalEntity);
        var p = await VisibleAsync(x.PmScheduleId, ct);
        if (x.ProposedBy != Me) throw new ForbiddenException("Only the person who proposed the change can withdraw it.");
        if (x.State != PmProposalStates.Proposed) throw new CodedException(409, SchedulingCodes.InvalidTransition, "This change was already decided or withdrawn.");
        x.State = PmProposalStates.Withdrawn;
        x.DecidedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmVersionRejected, SchedulingEntityTypes.PmSchedule, p.Id, new { proposal_id = x.Id },
            new { proposal_id = x.Id, state = x.State, withdrawn = true }), ct);
        return await ProposalAsync(x.Id, ct);
    }

    // ================================================================================================ PM7 suspend, PM8 resume, PM9 retire

    public async Task<PmScheduleView> SuspendAsync(Guid id, SuspendPmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Suspend, "You cannot suspend this PM schedule.", ct);
        if (p.State != PS.Active) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why the PM is suspended.");
        if (reason.Length > 500) throw new ValidationException("reason", "Keep the reason to 500 characters.");
        var today = await OrgTodayAsync(ct);
        if (request.Until is { } until && until <= today) throw new ValidationException("until", "The end date must be after today.");
        p.State = PS.Suspended;
        p.SuspendCause = PmSuspendCauses.Manual;
        p.SuspendReasonText = reason;
        p.SuspendUntil = request.Until;
        await db.SaveChangesAsync(ct);
        var instances = await db.Set<PmInstance>().Where(i => i.PmScheduleId == p.Id && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        foreach (var i in instances)
        {
            i.State = PmInstanceStates.Suspended;
            i.SuspendedAt = clock.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmSuspended, SchedulingEntityTypes.PmSchedule, p.Id, new { state = PS.Active },
            new { state = PS.Suspended, cause = PmSuspendCauses.Manual, until = request.Until, instances = instances.Count }, reason), ct);
        await parts.PmSuspendedAsync(new PmInstancesChanged(OrgId, p.Id, [.. instances.Select(i => i.Id)], PmSuspendCauses.Manual), ct); // K51
        return await GetAsync(p.Id, ct);
    }

    public async Task<PmScheduleView> ResumeAsync(Guid id, ResumePmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Suspend, "You cannot resume this PM schedule.", ct);
        if (p.State != PS.Suspended) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        await ResumeCoreAsync(p, Clean(request.Reason), null, ct);
        return await GetAsync(p.Id, ct);
    }

    /// <summary>G4-A2: the sweep's resume of a suspension whose end date was reached (system actor; same path as ResumeAsync).</summary>
    public async Task<bool> ResumeElapsedSuspensionAsync(Guid id, DateOnly today, CancellationToken ct = default)
    {
        var p = await db.Set<PmSchedule>().SingleOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || p.State != PS.Suspended || p.SuspendUntil is not { } until || until > today) return false;
        await ResumeCoreAsync(p, $"Suspension ended {until:yyyy-MM-dd}", until, ct);
        log.LogInformation("PM {PmScheduleId} resumed by the sweep: suspension ended", p.Id);
        return true;
    }

    private async Task ResumeCoreAsync(PmSchedule p, string? reason, DateOnly? endedUntil, CancellationToken ct)
    {
        p.State = PS.Active;
        p.SuspendCause = null;
        p.SuspendReasonText = null;
        p.SuspendUntil = null;
        await db.SaveChangesAsync(ct);
        object after = endedUntil is { } u ? new { state = PS.Active, suspend_until = u } : new { state = PS.Active };
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmResumed, SchedulingEntityTypes.PmSchedule, p.Id, new { state = PS.Suspended }, after, reason), ct);
        // PM8: fixed = next anchor on or after the resume date (no pile of overdue cycles; the gap is recorded on the rebase event)
        await RebaseInstancesAsync(p, "Resumed", ct, resume: true);
    }

    public async Task<PmRetireCheck> RetireCheckAsync(Guid id, CancellationToken ct = default)
    {
        var p = await VisibleAsync(id, ct);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Administer, "You cannot retire this PM schedule.", ct);
        return new PmRetireCheck(await orders.OpenItemsAsync(p.Id, ct), p.Regulated);
    }

    public async Task<PmScheduleView> RetireAsync(Guid id, RetirePmSchedule request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RefuseAi();
        var p = await VisibleAsync(id, ct, track: true);
        await EnsureOnAllTargetSitesAsync(p.Id, Actions.Administer, "You cannot retire this PM schedule.", ct);
        if (p.State == PS.Retired) throw Invalid(p);
        if (request.RowVersion != p.RowVersion) throw new ConcurrencyException(await ViewAsync(p, ct));
        var reason = Clean(request.Reason) ?? throw new ValidationException("reason", "Say why the PM is retired.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (p.Regulated && p.State != PS.Draft && !await db.Set<PmChangeProposal>().AnyAsync(x => x.PmScheduleId == p.Id && x.State == PmProposalStates.Approved
                && x.ChangedAttributes.Contains("retire") && x.BaseVersion == p.Version, ct))
        {
            throw new CodedException(409, SchedulingCodes.ProposalRequired, "Retiring a regulated PM needs an approved proposal (reason starting \"Retire:\") decided by another person.");
        }

        var items = await orders.OpenItemsAsync(p.Id, ct);
        var decisions = (request.Decisions ?? []).ToList();
        var missing = items.Where(i => !decisions.Any(d => d.ItemType == i.ItemType && d.ItemId == i.ItemId && IsDecision(d.Decision))).ToList();
        if (missing.Count > 0)
        {
            throw new CodedException(409, SchedulingCodes.DecisionsRequired, "Decide what happens to every open work order and clock of this PM first.",
                new Dictionary<string, object?> { ["items"] = missing });
        }

        if (decisions.FirstOrDefault(d => !items.Any(i => i.ItemType == d.ItemType && i.ItemId == d.ItemId) || !IsDecision(d.Decision)) is { } foreign)
        {
            throw new ValidationException("decisions", $"A decision names an item that is not open on this PM ({foreign.ItemType} {foreign.ItemId}), or an unknown decision.");
        }

        foreach (var d in decisions)
        {
            // K48: the cycle of an order cancelled here records retired_cancelled (the listener writes it in the order's cancel step)
            if (d.ItemType == PmRetireItemTypes.WorkOrder && d.Decision == PmRetireDecisions.Cancel) causes.Set(d.ItemId, PmCancelCauses.RetiredCancelled);
            await orders.ApplyRetireDecisionAsync(p.Id, d, reason, ct);
            if (d.ItemType == PmRetireItemTypes.WorkOrder && d.Decision == PmRetireDecisions.Convert) await ConvertCyclesAsync(p, d.ItemId, reason, ct);
        }

        var old = p.State;
        p.State = PS.Retired;
        p.RetiredAt = clock.UtcNow;
        p.RetiredBy = Me;
        p.RetireReason = reason;
        await db.SaveChangesAsync(ct);
        var instances = await db.Set<PmInstance>().Where(i => i.PmScheduleId == p.Id && i.State != PmInstanceStates.Retired).ToListAsync(ct);
        foreach (var i in instances) i.State = PmInstanceStates.Retired;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(SchedulingEvents.PmRetired, SchedulingEntityTypes.PmSchedule, p.Id, new { state = old },
            new { state = PS.Retired, decisions = decisions.Select(d => new { item_type = d.ItemType, item_id = d.ItemId, decision = d.Decision }), instances = instances.Count }, reason), ct);
        await parts.PmRetiredAsync(new PmInstancesChanged(OrgId, p.Id, [.. instances.Select(i => i.Id)], "retire"), ct); // K51
        return await GetAsync(p.Id, ct);
    }

    private static bool IsDecision(string? d) => d is PmRetireDecisions.Cancel or PmRetireDecisions.Keep or PmRetireDecisions.Convert;

    // ================================================================================================ preview (scr-pm-form)

    public async Task<PmPreviewResult> PreviewAsync(PmPreviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = await db.Set<Site>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == request.SiteId, ct) ?? throw new NotFoundException("Site");
        if (!await HasAsync(Actions.View, site.Id, ct)) throw new NotFoundException("Site");
        var max = await MaxIntervalAsync(ct);
        var triggers = new List<CalendarTrigger>();
        var errors = new Dictionary<string, string[]>();
        foreach (var (t, i) in (request.Triggers ?? []).Select((t, i) => (t, i)))
        {
            if (t.Kind != PmTriggerKinds.Calendar || t.Calendar is null) continue;
            foreach (var e in PmCalendar.Validate(t.Calendar, max)) errors[$"triggers[{i}].{e.Key}"] = [e.Value];
            triggers.Add(t.Calendar);
        }

        if (triggers.Count == 0) errors["triggers"] = ["Add a calendar trigger to see the next dates."];
        else if (errors.Keys.FirstOrDefault(k => k.StartsWith("triggers[", StringComparison.Ordinal)) is { } first) errors["triggers"] = errors[first];
        HardMaximum? hardMax = null;
        if (request.HardMaxValue is not null || request.HardMaxUnit is not null)
        {
            foreach (var e in PmCalendar.ValidateHardMax(request.HardMaxValue, request.HardMaxUnit, max)) errors[e.Key] = [e.Value];
            hardMax = new HardMaximum(request.HardMaxValue ?? 0, request.HardMaxUnit ?? string.Empty);
        }

        foreach (var e in PmCalendar.ValidateSeason(request.SeasonMonths)) errors[e.Key] = [e.Value];
        if (errors.Count > 0) throw new ValidationException(errors);
        var from = request.From ?? SiteDateMath.Today(clock, site.TimeZone);
        var dues = Rule(() => PmCalendar.Preview(new PmDueRule(triggers, hardMax, request.SeasonMonths), new PmAnchorState(from, null, null), request.Count ?? 6));
        return new PmPreviewResult(site.TimeZone, dues);
    }
}
