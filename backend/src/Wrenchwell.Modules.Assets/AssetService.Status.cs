using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Statuses and lifecycle (AST-15, AST-16, fn-ast-status-downtime, fn-ast-retire-guard). Transitions are append-only
/// events with reason, effective time (back-dating needs a reason) and recorded time (server clock); downtime is derived
/// from out-of-service and return events and never typed. Retire never deletes; disposed is terminal. The
/// return-to-service sign-off by a permitted role (WOM-47, D2a) is built with work orders (AST-15 S7).
/// </summary>
public sealed partial class AssetService
{
    internal const string OutOfServiceReasons = "out-of-service reason";
    internal const string RetirementReasons = "retirement reason";
    private const string AssetStatusChangedCode = "asset_status_changed";
    private const string ShutdownPromptSavepoint = "shutdown_prompt_read"; // Run 15 K (FX15-6)

    public async Task<AssetDetail> ChangeStatusAsync(Guid id, ChangeStatus req, CancellationToken ct = default)
    {
        var target = Clean(req.Status);
        var idleMove = target is AssetStatuses.Standby or AssetStatuses.Mothballed;
        // Run 12 R6 cluster G (F880, RS assets, conservative; supersedes F851, refines F836): the asset is loaded under site visibility FIRST, so
        // an asset the actor cannot see answers exactly what an unknown id answers (the unknown-id 404) and writes nothing - no cross-site
        // existence oracle
        var (asset, loc) = await LoadAsync(id, ct);
        // Run 12 R4 (SAF-60-AC6, SAF-58-AC5): one status change of an asset at a time; a second waits and then meets the newer row version.
        // Run 12 final-head review FR-4 (F1125): the row lock is taken only AFTER the visibility load (an out-of-site caller never holds it), and
        // the row is then re-read so the status and row-version checks below compare against the locked row; a location changed meanwhile
        // (a transfer) is checked for visibility again
        await db.Database.SqlQuery<int>($"SELECT 1 AS \"Value\" FROM app.asset WHERE id = {id} FOR NO KEY UPDATE").ToListAsync(ct);
        var locationBefore = asset.LocationId;
        await db.Entry(asset).ReloadAsync(ct);
        if (asset.LocationId != locationBefore) (asset, loc) = await LoadAsync(id, ct);
        // Run 12 R4 (S27, F502, SAF-60-AC4): the idle date and the return out of idle are a person's (one refusal row in its own unit). Run 12 R5
        // (F836, ruling on F820, RS assets): so is a manual return out of an out-of-service episode that began idle; the guard runs on the
        // visible asset before the return gate (a refused non-person writes exactly one refusal row and no gate row)
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            var idleReturnRaw = asset.Status is AssetStatuses.Standby or AssetStatuses.Mothballed && target == AssetStatuses.InService;
            var idleBegunReturn = asset.Status == AssetStatuses.OutOfService && target == AssetStatuses.InService
                                  && await IdlePeriods.CurrentAsync(db, asset.Id, loc.SiteId, ct) is not null;
            if (idleMove || idleReturnRaw || idleBegunReturn)
            {
                await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, RecordType, asset.Id, null,
                    new
                    {
                        actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = idleMove ? "idle_recorded" : "return_to_service", subject_kind = RecordType,
                        reason = "human_only", code = RegulatedActorGuard.Code,
                    }), ct);
                RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
            }
        }

        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("A disposed asset is terminal and cannot be reactivated.");
        var idleReturn = asset.Status is AssetStatuses.Standby or AssetStatuses.Mothballed && target == AssetStatuses.InService;

        await EnsureEditableAsync(asset, loc, ct);
        // Run 14 R3 (spec 2.4, RR27): the class's mothball verb and status confirmations (content; generic, no pack branch)
        var statusCfg = ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct));
        if (target == AssetStatuses.Mothballed && target != asset.Status) await packRules.EnsureVerbAsync(statusCfg?.MothballVerb, loc.SiteId, ct);
        var confirmed = (req.Confirmations ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var needed = (statusCfg?.StatusConfirmations ?? []).Where(x => x.Status == target && target != asset.Status).ToList();
        if (needed.FirstOrDefault(x => !confirmed.Contains(x.Code, StringComparer.Ordinal)) is { } missing)
        {
            throw new CodedException(422, AssetR5Codes.StatusConfirmationRequired, $"Confirm before this change: {missing.Label}.",
                new Dictionary<string, object?>
                {
                    ["required"] = needed.Select(x => new { code = x.Code, label = x.Label }).ToList(),
                    ["errors"] = new Dictionary<string, string[]> { ["confirmations"] = [$"Confirm: {missing.Label}."] },
                });
        }

        // Run 12 R4 (SAF-60-AC6): a second, simultaneous change to the status the first one already made is a conflict (409), not a stale form
        if (req.RowVersion != asset.RowVersion && target is not null && target == asset.Status)
        {
            throw new CodedException(409, AssetStatusChangedCode, $"The asset was just changed by someone else: it is already {asset.Status.Replace('_', ' ')}.");
        }

        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var to = target;
        if (to is null) errors["status"] = ["Choose the new status."];
        else if (!AssetStatuses.Operating.Contains(to)) errors["status"] = ["Choose in service, out of service, standby or mothballed. Use Retire or Dispose for those."];
        else if (to == asset.Status && to != AssetStatuses.OutOfService) errors["status"] = ["The asset already has this status."];
        // Run 9 R5 (PEN-38-AC2, SAF-38b): a mothballed asset returns to service or standby first; out of service moves to mothballed only after its
        // return (its downtime closes with a return), fork K672
        if ((asset.Status == AssetStatuses.Mothballed && to == AssetStatuses.OutOfService) || (asset.Status == AssetStatuses.OutOfService && to == AssetStatuses.Mothballed))
        {
            throw new CodedException(409, AssetR5Codes.TransitionNotAllowed,
                asset.Status == AssetStatuses.Mothballed
                    ? "A mothballed asset is not put out of service. Return it to service or standby first."
                    : "An out-of-service asset returns to service before it is mothballed.");
        }

        if (to == AssetStatuses.Mothballed)
        {
            // Run 14 R3 (spec 2.4): the class's content default when the request gives none
            if ((req.MothballIntervalDays ?? statusCfg?.MothballIntervalDays) is not { } days)
            {
                throw new CodedException(422, AssetR5Codes.MothballIntervalRequired, "Give the review interval in days (mothballIntervalDays) for a mothballed asset.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["mothballIntervalDays"] = ["Give the review interval in days."] } });
            }

            if (days is < 1 or > MothballIntervalMax) errors["mothballIntervalDays"] = [$"Use 1 to {MothballIntervalMax} days."];
        }
        else if (req.MothballIntervalDays is not null) errors["mothballIntervalDays"] = ["Only a move to mothballed takes a review interval."];

        var (reasonValueId, reasonLabel) = await ReasonAsync(OutOfServiceReasons, req.ReasonValueId, req.ReasonText, "reasonValueId", errors, ct);
        if (to == AssetStatuses.OutOfService && reasonLabel is null && !errors.ContainsKey("reasonValueId")) errors["reasonValueId"] = ["Choose a reason: out of service needs one."];
        if (to == AssetStatuses.OutOfService && asset.Status == AssetStatuses.OutOfService && reasonLabel is not null
            && await CurrentOutOfServiceReasonAsync(asset.Id, ct) == reasonLabel)
        {
            errors["reasonValueId"] = ["The asset is already out of service for this reason. Choose a different reason to change it."];
        }

        var (effectiveAt, backdate) = await EffectiveAsync(asset.Id, req.EffectiveAt, req.BackdateReason, errors, ct);
        if (req.IdleSince is not null && !idleMove) errors["idleSince"] = ["Only a move to standby or mothballed takes an idle date."];
        if (errors.Count > 0) throw new ValidationException(errors);
        // Run 12 R4 (SAF-60-AC4): the idle date is the site-local date the asset became idle, today when not given, never after today
        DateOnly? idleSince = null;
        if (idleMove)
        {
            var today = await R5Reads.LocalDateAsync(db, loc.SiteId, clock.UtcNow, ct);
            // review fix cluster E (fixitems_r4 2): a move out of an idle period (the other idle status, or an out-of-service episode that began
            // idle) keeps the period's idle date; a person may enter an earlier date, never a later one (that would shorten the idle period)
            var current = asset.Status is AssetStatuses.Standby or AssetStatuses.Mothballed or AssetStatuses.OutOfService
                ? await IdlePeriods.CurrentAsync(db, asset.Id, loc.SiteId, ct)
                : null;
            idleSince = req.IdleSince ?? current ?? today;
            if (idleSince > today)
            {
                throw new CodedException(422, EquipmentR12Codes.IdleSinceInFuture, "The idle date cannot be after today at the asset's site.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["idleSince"] = ["The idle date cannot be in the future."] } });
            }

            if (current is { } kept && idleSince > kept)
            {
                throw new CodedException(422, EquipmentR12Codes.IdleSinceAfterCurrent, $"The asset has been idle since {kept:yyyy-MM-dd}; the idle date cannot be later than that.",
                    new Dictionary<string, object?> { ["errors"] = new Dictionary<string, string[]> { ["idleSince"] = [$"Give {kept:yyyy-MM-dd} or an earlier date."] } });
            }
        }

        // Run 3 R6a F101 (WOM-47): leaving an open out-of-service episode needs the sign-off on its work order
        // Run 13 R4 (FLT-48-AC2, FL21): an open official order blocks the return first, with no override (409 official_order_open)
        if (asset.Status == AssetStatuses.OutOfService && to != AssetStatuses.OutOfService) await returnGate.EnsureNoOpenOrderAsync(asset.Id, loc.SiteId, ct);
        if (asset.Status == AssetStatuses.OutOfService && to != AssetStatuses.OutOfService) await returnGate.EnsureCalibrationPassedAsync(asset.Id, loc.SiteId, ct); // Run 15 R6 (FDA-28, F1616)
        if (asset.Status == AssetStatuses.OutOfService && to != AssetStatuses.OutOfService) await EnsureNoOpenEpisodeAsync(asset.Id, ct);
        // Run 13 R3 (FL19, FLT-42): a return out of service with overdue regulated items (class pack data), decided before anything is written
        var overdueDecision = asset.Status == AssetStatuses.OutOfService && to == AssetStatuses.InService
            ? await returnGate.DecideOverdueAsync(asset.Id, loc.SiteId, req.OverdueRegulatedReason, "status", null, ct)
            : null;
        // Run 12 R4 (S38, F529, SAF-60): a return out of standby or mothballed passes the return-to-service gate (the idle tiers); review fix
        // cluster E (fixitems_r4 1, Tier 1 candidate): so does a return out of an out-of-service episode that began idle (the gate asks nothing
        // when the episode did not)
        if (idleReturn || (asset.Status == AssetStatuses.OutOfService && to == AssetStatuses.InService)) await returnGate.EnsureIdleReturnAsync(asset.Id, loc.SiteId, ct);

        var from = asset.Status;
        var interval = to == AssetStatuses.Mothballed ? req.MothballIntervalDays ?? statusCfg?.MothballIntervalDays : null;
        var storedConfirmations = needed.Count > 0 ? needed.Select(x => x.Code).ToList() : null; // Run 14 R3: what the person confirmed
        await AddStatusEventAsync(asset, from, to!, reasonValueId, Clean(req.ReasonText), effectiveAt, backdate, ct, mothballIntervalDays: interval, idleSince: idleSince);
        asset.Status = to!;
        await db.SaveChangesAsync(ct);
        var reasonChange = from == AssetStatuses.OutOfService && to == AssetStatuses.OutOfService;
        await audit.WriteAsync(new AuditEntry(reasonChange ? "asset.out_of_service_reason_changed" : "asset.status_changed", RecordType, asset.Id,
            new { status = from },
            new
            {
                status = to, reason = reasonLabel, effective_at = effectiveAt, recorded_at = clock.UtcNow, backdate_reason = backdate, mothball_interval_days = interval,
                confirmations = storedConfirmations,
                // Run 13b R3 (HCF-50-AC1, additive): the person's reason for a return with open or overdue regulated items, on the status row itself
                overdue_regulated_reason = overdueDecision is null ? null : req.OverdueRegulatedReason?.Trim(),
            },
            reasonLabel, SiteId: loc.SiteId, FieldName: "status"), ct);
        if (idleSince is { } idle)
        {
            await audit.WriteAsync(new AuditEntry(AssetR12Events.IdleRecorded, RecordType, asset.Id, null,
                new { asset_id = asset.Id, status = to, idle_since = idle, effective_at = effectiveAt }, null, SiteId: loc.SiteId), ct);
        }

        await returnGate.AnswerOverdueAsync(overdueDecision, ct); // Run 13 R3 (FL19): the warned return's event and notice, same unit
        // Run 13b R2 (HR13, HCF-26): a move into out of service answers the shutdown prompts of the asset (never a block, a failed read is swallowed)
        if (to == AssetStatuses.OutOfService && from != AssetStatuses.OutOfService)
        {
            IReadOnlyList<ShutdownPromptReads.Prompt> prompts = [];
            // Run 15 K (FX15-6): the read runs under a savepoint, so a database error in it (which aborts a PostgreSQL transaction even when
            // caught here) is rolled back to the savepoint and the status change, its audit row and the idle side effects still commit
            var tx = db.Database.CurrentTransaction;
            if (tx is not null) await tx.CreateSavepointAsync(ShutdownPromptSavepoint, ct);
            try
            {
                prompts = await ShutdownPromptReads.ForAssetAsync(db, asset.Id, loc.SiteId, ShutdownPromptReads.OutOfService, ct);
                if (tx is not null) await tx.ReleaseSavepointAsync(ShutdownPromptSavepoint, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _ = ex; // D4: the status change stands; the prompt is advisory
                prompts = [];
                if (tx is not null) await tx.RollbackToSavepointAsync(ShutdownPromptSavepoint, CancellationToken.None);
            }

            if (prompts.Count > 0)
                return await DetailAsync(id, ct) with
                {
                    Prompts = [.. prompts.Select(p => new ShutdownPromptView(p.Code, p.RecordType, p.PackCode, p.AssetId, p.Event, "This asset is now out of service. Open an impairment record?"))],
                };
        }

        return await DetailAsync(id, ct);
    }

    /// <summary>AST-16: retire records date, reason and user; blocked while active children exist unless they are retired or detached in the same action.</summary>
    public async Task<AssetDetail> RetireAsync(Guid id, RetireAsset req, CancellationToken ct = default)
    {
        // Run 14 R5 (REF-58-AC7, spec 3.8): the asset row lock serializes two retires and a decision taken at the same moment (read after the lock)
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {id} FOR UPDATE", ct);
        var (asset, loc) = await LoadAsync(id, ct);
        // Run 14 R5 (RR22, spec 3.8): a class that declares a retire verb or retire guards is retired by a person (403 regulated_action_person_only,
        // audited) holding the class retire verb at the site; every other class retires as built
        var retireCfg = await ClassConfigFallback.RetireConfigAsync(db, asset.Id, ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)), ct, clock.UtcNow); // Run 13b R3 (HCF-50)
        var guardedRetire = retireCfg is not null && (retireCfg.RetireVerb is not null || retireCfg.RetireGuardCodes.Count > 0);
        if (guardedRetire) await packRules.EnsurePersonForActionAsync(asset.Id, "retire", ct);
        await EnsureEditableAsync(asset, loc, ct);
        if (guardedRetire) await packRules.EnsureVerbAsync(retireCfg!.RetireVerb, loc.SiteId, ct);
        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var (reasonValueId, reasonLabel) = await ReasonAsync(RetirementReasons, req.ReasonValueId, req.ReasonText, "reasonValueId", errors, ct);
        if (reasonLabel is null && !errors.ContainsKey("reasonValueId")) errors["reasonValueId"] = ["Choose a reason for retiring."];
        var mode = Clean(req.Children) ?? "block";
        if (mode is not ("block" or "retire" or "detach")) errors["children"] = ["Choose block, retire or detach for the child assets."];
        var (effectiveAt, backdate) = await EffectiveAsync(asset.Id, req.EffectiveAt, req.BackdateReason, errors, ct);
        if (errors.Count > 0) throw new ValidationException(errors);
        if (await db.Set<AssetTransfer>().AnyAsync(t => t.AssetId == id && (t.Status == "requested" || t.Status == "approved"), ct))
        {
            throw new ConflictException("A transfer is open for this asset. Complete or cancel it before retiring.");
        }

        await tree.LockAsync(ct);
        var descendants = await tree.DescendantsAsync(id, ct);
        var liveChildren = await db.Set<Asset>().Where(a => descendants.Contains(a.Id) && a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed).ToListAsync(ct);
        if (liveChildren.Count > 0 && mode == "block")
        {
            throw new ConflictException($"Retire is blocked: {liveChildren.Count} active child asset(s) exist. Retire them or detach them in the same action.");
        }

        // R3 (D13): every child this action changes is checked first (edit at its own site, its edit restriction), so the
        // whole action is refused before anything changes
        await EnsureChildrenEditableAsync(mode == "detach" ? liveChildren.Where(c => c.ParentAssetId == id).ToList() : liveChildren, ct);
        // custody (D12, spec 4.6): neither the asset nor a child this action retires may be checked out; after the R3 checks, before any change
        await CustodyGuard.EnsureNotCheckedOutAsync(db, access, mode == "retire" ? liveChildren.Select(c => c.Id).Append(asset.Id) : [asset.Id], ct);

        // Run 14 R7 (FX14-1, K2; WOM-47): an asset held out of service by an open episode (with or without a work order) is not retired, so retiring
        // and reactivating can never return it to service without the sign-off. Every asset this action retires is checked before any change (all or
        // none); 409 retire_blocked names the episode, audited assets.retire.blocked in its own unit (once per client operation id). Disclosed:
        // retiring broken equipment now needs the release with its sign-off first. The direct call (the R5 retire_guards hook runs for pack classes only).
        foreach (var held in mode == "retire" ? [.. liveChildren, asset] : new List<Asset> { asset })
        {
            if (await Wrenchwell.Data.OutOfServiceEpisodes.OpenEpisodeEventAsync(db, held.Id, ct) is not { } episode) continue;
            await EpisodeRetireBlockedAsync(asset.Id, held.Id, episode, ct);
            throw new CodedException(409, AssetRetireCodes.RetireBlocked, "Release the out-of-service episode with its sign-off before retiring.",
                new Dictionary<string, object?>
                {
                    ["episodeId"] = episode, ["assetId"] = held.Id,
                    ["blockers"] = new[] { new { kind = EpisodeBlockerKind, id = episode, label = "Open out-of-service episode", decided = false, acceptsDecision = false, assetId = held.Id } },
                });
        }

        // Run 14 R5 (REF-58-AC1, AC2; spec 3.8, RR22): the retire guards of every asset this action retires run before any change (all or none):
        // an open regulated clock or PM cycle without a retire decision refuses 409 retire_blocked listing each with its asset, audited
        // assets.retire.blocked in its own transaction; a child's own class verb is needed too
        List<Asset> scope = mode == "retire" ? [.. liveChildren, asset] : [asset];
        foreach (var child in scope.Where(a => a.Id != asset.Id))
        {
            var childCfg = ClassPackRules.Config(await structure.ClassAsync(child.AssetClassId, ct));
            if (childCfg?.RetireVerb is { } childVerb) await packRules.EnsureVerbAsync(childVerb, (await structure.LocationAsync(child.LocationId, ct))!.SiteId, ct);
        }

        var disposalSvc = DisposalService();
        var (retireBlocking, retireDecisions) = await disposalSvc.RetireCheckAsync(scope, ct);
        if (retireBlocking.Count > 0)
        {
            await disposalSvc.RetireBlockedAsync(asset.Id, retireBlocking, ct);
            throw new CodedException(409, AssetRetireCodes.RetireBlocked, "This asset cannot be retired while these items are open. Record a decision for each first.",
                new Dictionary<string, object?>
                {
                    ["blockers"] = retireBlocking.Select(b => new { kind = b.Kind, id = b.Id, label = b.Label, decided = b.Decided, acceptsDecision = b.AcceptsDecision, assetId = b.AssetId }).ToList(),
                });
        }

        var affected = new List<object>();
        if (mode == "detach")
        {
            foreach (var child in liveChildren.Where(c => c.ParentAssetId == id))
            {
                await tree.MoveSubtreeAsync(child.Id, null, ct);
                child.ParentAssetId = null;
                affected.Add(new { asset_id = child.Id, action = "detached" });
            }
        }
        else if (mode == "retire")
        {
            foreach (var child in liveChildren)
            {
                await RetireOneAsync(child, reasonValueId, $"Parent {asset.ShortCode} retired", effectiveAt, backdate, ct);
                affected.Add(new { asset_id = child.Id, action = "retired" });
            }
        }

        var from = asset.Status;
        await RetireOneAsync(asset, reasonValueId, Clean(req.ReasonText), effectiveAt, backdate, ct);
        await db.SaveChangesAsync(ct);
        // Run 14 R5 (spec 3.8, 4): in this transaction, the guards end what the retire decisions closed; a kept_open item keeps running
        await disposalSvc.OnRetiredAsync(scope, retireDecisions, ct);
        await audit.WriteAsync(new AuditEntry("asset.retired", RecordType, asset.Id, new { status = from },
            new
            {
                status = AssetStatuses.Retired, reason = reasonLabel, effective_at = effectiveAt, backdate_reason = backdate, children = affected,
                decision_ids = retireDecisions.Select(d => d.Id).ToList(),
            }, reasonLabel, SiteId: loc.SiteId, FieldName: "status"), ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>
    /// R3 (D13): the caller must be able to change every child an action reaches: Assets.Edit at the child's own site and
    /// the child's edit restriction. Refused as a whole with 403 before anything changes; the message names no child and
    /// no site (the caller may not be able to see them). Local to retire and transfer; EnsureEditableAsync is unchanged.
    /// </summary>
    internal async Task EnsureChildrenEditableAsync(IReadOnlyCollection<Asset> children, CancellationToken ct)
    {
        foreach (var group in children.GroupBy(c => c.LocationId))
        {
            var loc = await structure.LocationAsync(group.Key, ct);
            if (loc is null || !await access.HasForSiteAsync(Areas.Assets, Actions.Edit, loc.SiteId, ct)) throw ChildrenRefused();
            foreach (var child in group)
            {
                if (await restrictions.ForAssetAsync(child, ct) is { Restricted: true, UserHoldsRole: false }) throw ChildrenRefused();
            }
        }
    }

    private static ForbiddenException ChildrenRefused() => new("Child assets at a site you cannot change.");

    private async Task RetireOneAsync(Asset a, Guid? reasonValueId, string? reasonText, DateTimeOffset effectiveAt, string? backdate, CancellationToken ct)
    {
        await AddStatusEventAsync(a, a.Status, AssetStatuses.Retired, reasonValueId, reasonText ?? (reasonValueId is null ? "Retired" : null), effectiveAt, backdate, ct);
        a.Status = AssetStatuses.Retired;
        a.RetiredAt = effectiveAt;
        a.RetiredBy = access.IsSystem ? null : access.ActorId;
        a.RetirementReasonId = reasonValueId;
        await db.SaveChangesAsync(ct);
        // retention clock starts at retirement (record type "asset", trigger event retired); status events and tag history follow the asset
        await retention.StampAsync(RecordType, a.Id, effectiveAt, ct);
        await DocumentService.StampForAssetAsync(db, retention, a.Id, effectiveAt, ct); // R5c: documents follow the asset (AST-16 S3)
    }

    /// <summary>AST-16 S5 / AST-15 S6: a retired asset returns to service with a reason and a fresh tag uniqueness check; disposed never does.</summary>
    public async Task<AssetDetail> ReactivateAsync(Guid id, ReactivateAsset req, CancellationToken ct = default)
    {
        var (asset, loc) = await LoadAsync(id, ct);
        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("A disposed asset is terminal and cannot be reactivated.");
        await EnsureEditableAsync(asset, loc, ct, allowRetired: true);
        if (asset.Status != AssetStatuses.Retired) throw new ConflictException("Only a retired asset can be reactivated.");
        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var reason = Clean(req.Reason);
        if (reason is null) errors["reason"] = ["Give a reason for reactivating."];
        else if (reason.Length > 1000) errors["reason"] = ["Keep the reason to 1000 characters."];
        if (!loc.Open) errors["reason"] = ["The asset's location or site is closed. Transfer it to an open location first."];
        var newTag = Clean(req.NewTag);
        if (newTag is not null)
        {
            if (newTag.Length > 100) errors["newTag"] = ["Keep the tag to 100 characters."];
            else if (await TagHolderAsync(newTag, asset.Id, ct) is { } h) errors["newTag"] = [$"Tag {newTag} is already used by {h}, which is not retired."];
        }
        else if (await TagHolderAsync(asset.Tag, asset.Id, ct) is { } holder)
        {
            errors["newTag"] = [$"Tag {asset.Tag} is now used by {holder}. Give a new tag to reactivate."];
        }

        if (asset.ParentAssetId is { } parentId && await db.Set<Asset>().AnyAsync(p => p.Id == parentId && (p.Status == AssetStatuses.Retired || p.Status == AssetStatuses.Disposed), ct))
        {
            errors["reason"] = ["The parent asset is retired. Reactivate the parent first."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        // Run 13 Gate 4 (CS13-1 P3, CS13-2; Tier 1 candidates): a reactivation puts the vehicle in service, so it passes the status route's return
        // gates: an open official order blocks it with no override (retire then reactivate never clears an order), then the FLT-42 overdue decision
        await returnGate.EnsureNoOpenOrderAsync(asset.Id, loc.SiteId, ct);
        await returnGate.EnsureCalibrationPassedAsync(asset.Id, loc.SiteId, ct); // Run 15 R6 (FDA-28, F1616): a reactivation is a return to service
        var overdueDecision = await returnGate.DecideOverdueAsync(asset.Id, loc.SiteId, req.OverdueRegulatedReason, "reactivate", null, ct);
        var oldTag = asset.Tag;
        if (newTag is not null && NormalizeTag(newTag) != asset.TagNormalized) await ReplaceTagAsync(asset, newTag, "Reactivated with a new tag", ct);
        await AddStatusEventAsync(asset, AssetStatuses.Retired, AssetStatuses.InService, null, reason, clock.UtcNow, null, ct);
        asset.Status = AssetStatuses.InService;
        asset.RetiredAt = null;
        asset.RetiredBy = null;
        asset.RetirementReasonId = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.reactivated", RecordType, asset.Id, new { status = AssetStatuses.Retired, tag = oldTag },
            new { status = AssetStatuses.InService, tag = asset.Tag }, reason, SiteId: loc.SiteId, FieldName: "status"), ct);
        await returnGate.AnswerOverdueAsync(overdueDecision, ct); // Run 13 Gate 4 (CS13-2): the warned return's event and notice, same unit
        return await DetailAsync(id, ct);
    }

    /// <summary>
    /// Run 13 R4 (FLT-51-AC6; FL3, seam G11): the correction of a disposed vehicle's disposal date by a person (the protected field "disposal"):
    /// person only (403), the class's dispose verb at the site, a reason of 3 to 1000 characters, a date not after the site's today; audited
    /// assets.protectedfield.changed with the old and the new date, the actor kind and the source, in the same transaction.
    /// </summary>
    public async Task<AssetDetail> CorrectDisposalDateAsync(Guid id, CorrectDisposalDate req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {id} FOR UPDATE", ct);
        var (asset, loc) = await LoadAsync(id, ct);
        var packCfg = ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)) ?? throw new NotFoundException("Asset");
        await packRules.EnsurePersonForActionAsync(asset.Id, "dispose", ct);
        await packRules.EnsureVerbAsync(packCfg.DisposeVerb, loc.SiteId, ct);
        if (asset.Status != AssetStatuses.Disposed || asset.DisposalDate is not { } old) throw new ConflictException("Only a disposed asset has a disposal date to correct.");
        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var reason = Clean(req.Reason);
        if (reason is null || reason.Length is < 3 or > 1000) throw new ValidationException("reason", "Say why the disposal date is corrected, in 3 to 1000 characters.");
        if (req.DisposalDate is not { } date) throw new ValidationException("disposalDate", "Give the disposal date.");
        // Run 13 R5 F1288: "not in the future" is the DATABASE business date (BusinessDate.TodayAsync), the same clock DisposeAsync uses
        if (date > await BusinessDate.TodayAsync(db, ct)) throw new ValidationException("disposalDate", "The disposal date cannot be in the future.");
        if (date == old) throw new ValidationException("disposalDate", "The disposal date is already this date.");
        asset.DisposalDate = date;
        await db.SaveChangesAsync(ct);
        await packRules.ChangedAsync(asset.Id, loc.SiteId, "disposal_date", old.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), reason, ct);
        return await DetailAsync(id, ct);
    }

    /// <summary>
    /// Disposed is terminal (AST-15 S6): date, method and value are recorded; no later change is possible, except the person's correction of the
    /// disposal date (<see cref="CorrectDisposalDateAsync"/>, FLT-51-AC6). Run 13 fix round 2 (A7): this summary moved back here from above that method.
    /// </summary>
    public async Task<AssetDetail> DisposeAsync(Guid id, DisposeAsset req, CancellationToken ct = default)
    {
        // Run 13 R1 (FLT-17 AC6): the asset row lock serializes two disposals and a hold placed at the same moment (read after the lock)
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.asset WHERE id = {id} FOR UPDATE", ct);
        var (asset, loc) = await LoadAsync(id, ct);
        // Run 13 R1 (FL5; FLT-17 AC4): an asset of a pack class is disposed by a person holding the class dispose verb at its site. Run 13 R4
        // (FLT-51-AC6): the person-only refusal comes first, so a non-person is refused 403 even on a disposed vehicle
        var packCfg = ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct));
        if (packCfg is not null) await packRules.EnsurePersonForActionAsync(asset.Id, "dispose", ct);
        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("This asset is already disposed; disposed is terminal.");
        await EnsureEditableAsync(asset, loc, ct, allowRetired: true);
        if (packCfg is not null) await packRules.EnsureVerbAsync(packCfg.DisposeVerb, loc.SiteId, ct);

        if (req.RowVersion != asset.RowVersion) throw new ConcurrencyException();
        var errors = new Dictionary<string, string[]>();
        var today = await BusinessDate.TodayAsync(db, ct);
        if (req.DisposalDate is not { } date) errors["disposalDate"] = ["Disposal date is required."];
        else if (date > today) errors["disposalDate"] = ["The disposal date cannot be in the future."];
        var method = Clean(req.DisposalMethod);
        if (method is { Length: > 100 }) errors["disposalMethod"] = ["Keep the method to 100 characters."];
        ValidateMoney(errors, "disposalValue", req.DisposalValue, "Disposal value");
        // Run 13 R1 (FLT-17 AC2): a pack class names its own disposal reason list (by code); the core retirement reasons are not in it
        var (reasonValueId, reasonLabel) = packCfg?.DisposalReasonList is { } listCode
            ? await PackReasonAsync(listCode, req.ReasonValueId, req.ReasonText, errors, ct)
            : await ReasonAsync(RetirementReasons, req.ReasonValueId, req.ReasonText, "reasonValueId", errors, ct);
        if (reasonLabel is null && !errors.ContainsKey("reasonValueId")) errors["reasonValueId"] = ["Choose a reason for disposal."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (await db.Set<Asset>().AnyAsync(c => c.ParentAssetId == id && c.Status != AssetStatuses.Retired && c.Status != AssetStatuses.Disposed, ct))
        {
            throw new ConflictException("Dispose is blocked while active child assets exist. Retire or detach them first.");
        }

        if (await db.Set<AssetTransfer>().AnyAsync(t => t.AssetId == id && (t.Status == "requested" || t.Status == "approved"), ct))
        {
            throw new ConflictException("A transfer is open for this asset. Complete or cancel it before disposing.");
        }

        await CustodyGuard.EnsureNotCheckedOutAsync(db, access, [asset.Id], ct); // custody (D12, spec 4.6)

        // Run 13 R1 (FL5, RS-15): the guards of the class; an open blocker without a recorded decision refuses (audited in its own transaction)
        IReadOnlyList<DisposalDecisionView> decisions = [];
        if (packCfg is not null && packCfg.DisposalGuards.Count > 0)
        {
            var disposal = DisposalService();
            var open = await disposal.BlockersAsync(asset.Id, packCfg, ct);
            var blocking = open.Where(o => !(o.Blocker.AcceptsDecision && o.DecisionId is not null)).Select(o => o.Blocker).ToList();
            if (blocking.Count > 0)
            {
                await disposal.BlockedAsync(asset.Id, blocking, ct);
                throw new CodedException(409, AssetPackClassCodes.DisposalBlocked, "This asset cannot be disposed while these items are open.",
                    new Dictionary<string, object?> { ["blockers"] = blocking.Select(b => new { kind = b.Kind, id = b.Id, label = b.Label, acceptsDecision = b.AcceptsDecision }).ToList() });
            }

            var decided = open.Where(o => o.DecisionId is not null).Select(o => o.DecisionId!.Value).ToHashSet();
            decisions = [.. (await disposal.DecisionsAsync(asset.Id, ct)).Where(d => decided.Contains(d.Id))];
        }

        var from = asset.Status;
        var now = clock.UtcNow;
        await AddStatusEventAsync(asset, from, AssetStatuses.Disposed, reasonValueId, Clean(req.ReasonText), now, null, ct);
        asset.Status = AssetStatuses.Disposed;
        asset.DisposalDate = req.DisposalDate;
        asset.DisposalMethod = method;
        asset.DisposalValue = req.DisposalValue;
        if (asset.RetiredAt is null)
        {
            asset.RetiredAt = now;
            asset.RetiredBy = access.IsSystem ? null : access.ActorId;
            asset.RetirementReasonId = reasonValueId;
        }

        await db.SaveChangesAsync(ct);
        await retention.StampAsync(RecordType, asset.Id, asset.RetiredAt.Value, ct);
        await DocumentService.StampForAssetAsync(db, retention, asset.Id, asset.RetiredAt.Value, ct); // R5c: documents follow the asset
        if (packCfg is not null)
            foreach (var g in disposalGuards.Where(g => packCfg.DisposalGuards.Contains(g.Code, StringComparer.Ordinal))) await g.OnDisposedAsync(asset.Id, decisions, ct);
        var reasonCode = reasonValueId is { } rv ? await db.Set<ConfigListValue>().AsNoTracking().Where(v => v.Id == rv).Select(v => v.Code).SingleOrDefaultAsync(ct) : null;
        await audit.WriteAsync(new AuditEntry("asset.disposed", RecordType, asset.Id, new { status = from },
            new { status = AssetStatuses.Disposed, disposal_date = req.DisposalDate, disposal_method = method, disposal_value = req.DisposalValue, reason = reasonLabel,
                  reasonCode, decisionIds = decisions.Select(d => d.Id).ToList() },
            reasonLabel, SiteId: loc.SiteId, FieldName: "status"), ct);
        return await DetailAsync(id, ct);
    }

    private const int MothballIntervalMax = 3660; // ck_asset_status_event_mothball_interval_days (M099)

    private async Task<Guid> AddStatusEventAsync(Asset a, string from, string to, Guid? reasonValueId, string? reasonText, DateTimeOffset effectiveAt, string? backdate,
        CancellationToken ct, string? source = null, Guid? workOrderId = null, Guid? signoffRef = null, Guid? clientId = null, int? mothballIntervalDays = null,
        DateOnly? idleSince = null)
    {
        var id = clientId ?? Ids.New(); // Run 8 MR8-10: validated v7 and replay-checked by the caller
        db.Add(new AssetStatusEvent
        {
            OrgId = a.OrgId, Id = id, AssetId = a.Id, FromStatus = from, ToStatus = to, ReasonValueId = reasonValueId, ReasonText = reasonText,
            EffectiveAt = effectiveAt, BackdateReason = backdate, LocationIdAtTime = a.LocationId,
            Source = source, WorkOrderId = workOrderId, // R5a F69 (M039): null on the asset screen's rows (read as manual)
            SignoffRef = signoffRef, // R6a F101: the return-to-service sign-off signature
            MothballIntervalDays = mothballIntervalDays, // Run 9 R5 (PEN-38-AC1): the review interval of a move to mothballed
            IdleSince = idleSince, // Run 12 R4 (SAF-60): the idle date of a move to standby or mothballed
        });
        await db.SaveChangesAsync(ct);
        return id;
    }

    /// <summary>
    /// The effective time: now when not given; never in the future; never before the asset's latest status event; a time
    /// in the past (beyond clock skew) is a back-date and needs a reason (AST-15 S3).
    /// </summary>
    private async Task<(DateTimeOffset At, string? Backdate)> EffectiveAsync(Guid assetId, DateTimeOffset? requested, string? backdateReason, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var at = requested?.ToUniversalTime() ?? now;
        at = new DateTimeOffset(at.Ticks - (at.Ticks % 10), TimeSpan.Zero);
        var last = await db.Set<AssetStatusEvent>().Where(e => e.AssetId == assetId).OrderByDescending(e => e.EffectiveAt).Select(e => (DateTimeOffset?)e.EffectiveAt).FirstOrDefaultAsync(ct);
        if (at > now + ClockSkew) errors["effectiveAt"] = ["The effective time cannot be in the future."];
        else if (last is { } l && at < l) errors["effectiveAt"] = [$"The effective time must be after the last status change ({l:yyyy-MM-dd HH:mm} UTC)."];
        var reason = Clean(backdateReason);
        var backdated = at < now - ClockSkew;
        if (backdated && reason is null) errors["backdateReason"] = ["Give a reason for back-dating the effective time."];
        if (reason is { Length: > 500 }) errors["backdateReason"] = ["Keep the reason to 500 characters."];
        return (at, backdated ? reason : null);
    }

    /// <summary>Run 13 R1 (FLT-17 AC2): a disposal reason from the list of the class (config list by code), required.</summary>
    private async Task<(Guid? Id, string? Label)> PackReasonAsync(string listCode, Guid? valueId, string? text, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var t = Clean(text);
        if (t is { Length: > 1000 }) errors["reasonText"] = ["Keep the reason to 1000 characters."];
        if (valueId is null) return (null, null);
        var label = await (from v in db.Set<ConfigListValue>()
                           join l in db.Set<ConfigList>() on v.ListId equals l.Id
                           where v.Id == valueId && l.Code == listCode && v.Active
                           select v.Label).SingleOrDefaultAsync(ct);
        if (label is null)
        {
            errors["reasonValueId"] = ["Choose a reason from the disposal reason list of this class."];
            return (null, t);
        }

        return (valueId, t is null ? label : $"{label}: {t}");
    }

    /// <summary>A reason from the named configuration list (an active value) and/or free text; returns the value id and a display label.</summary>
    internal async Task<(Guid? Id, string? Label)> ReasonAsync(string listName, Guid? valueId, string? text, string field, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var t = Clean(text);
        if (t is { Length: > 1000 }) errors["reasonText"] = ["Keep the reason to 1000 characters."];
        if (valueId is null) return (null, t);
        var label = await (from v in db.Set<ConfigListValue>()
                           join l in db.Set<ConfigList>() on v.ListId equals l.Id
                           where v.Id == valueId && l.NameNormalized == listName && v.Active
                           select v.Label).SingleOrDefaultAsync(ct);
        if (label is null)
        {
            errors[field] = ["Choose a reason from the list."];
            return (null, t);
        }

        return (valueId, t is null ? label : $"{label}: {t}");
    }

    private async Task<string?> CurrentOutOfServiceReasonAsync(Guid assetId, CancellationToken ct)
    {
        var e = await db.Set<AssetStatusEvent>().Where(x => x.AssetId == assetId && x.ToStatus == AssetStatuses.OutOfService)
            .OrderByDescending(x => x.EffectiveAt).ThenByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        if (e is null) return null;
        var labels = await ReasonLabelsAsync([e], ct);
        return labels.GetValueOrDefault(e.Id);
    }

    internal async Task<Dictionary<Guid, string?>> ReasonLabelsAsync(IReadOnlyList<AssetStatusEvent> events, CancellationToken ct)
    {
        var valueIds = events.Where(e => e.ReasonValueId != null).Select(e => e.ReasonValueId!.Value).Distinct().ToList();
        var labels = await db.Set<ConfigListValue>().Where(v => valueIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        return events.ToDictionary(e => e.Id, e =>
        {
            var l = e.ReasonValueId is { } v ? labels.GetValueOrDefault(v) : null;
            return l is null ? e.ReasonText : e.ReasonText is null ? l : $"{l}: {e.ReasonText}";
        });
    }

    /// <summary>
    /// Derived downtime (AST-15 S2, fn-ast-status-downtime): an interval opens when the asset goes out of service and
    /// closes when it leaves out of service, by effective times; a second out-of-service while out is a reason change on
    /// the open interval, not a new interval; an open interval is legal. Deterministic code (DI4).
    /// </summary>
    public static List<DowntimeInterval> DeriveDowntime(IEnumerable<(string From, string To, DateTimeOffset EffectiveAt, DateTimeOffset RecordedAt, string? Reason)> events)
    {
        var result = new List<DowntimeInterval>();
        DateTimeOffset? start = null;
        string? reason = null;
        foreach (var e in events.OrderBy(x => x.EffectiveAt).ThenBy(x => x.RecordedAt))
        {
            if (e.To == AssetStatuses.OutOfService && e.From != AssetStatuses.OutOfService)
            {
                start = e.EffectiveAt;
                reason = e.Reason;
            }
            else if (e.From == AssetStatuses.OutOfService && e.To == AssetStatuses.OutOfService)
            {
                reason = e.Reason;
            }
            else if (e.From == AssetStatuses.OutOfService && start is { } s)
            {
                result.Add(new DowntimeInterval(s, e.EffectiveAt, Hours(s, e.EffectiveAt), reason));
                start = null;
                reason = null;
            }
        }

        if (start is { } open) result.Add(new DowntimeInterval(open, null, null, reason));
        return result;
    }

    /// <summary>
    /// Run 9 R5 (PEN-37-AC5, D17): the derived downtime with the holds marked as downtime merged in. A marked hold counts from its start to its
    /// restore (open while active); overlapping intervals count once (the union), so a marked hold inside an out-of-service interval adds nothing.
    /// No marked hold: the out-of-service intervals unchanged.
    /// </summary>
    public static List<DowntimeInterval> MergeDowntime(List<DowntimeInterval> outOfService, IEnumerable<(DateTimeOffset Start, DateTimeOffset? End, string? Reason)> markedHolds)
    {
        var holds = markedHolds.ToList();
        if (holds.Count == 0) return outOfService;
        var all = outOfService.Select(d => (d.Start, d.End, d.Reason)).Concat(holds).OrderBy(x => x.Start).ToList();
        var result = new List<DowntimeInterval>();
        DateTimeOffset? start = null, end = null;
        string? reason = null;
        var open = false;
        foreach (var (s, e, r) in all)
        {
            if (start is null)
            {
                (start, end, reason, open) = (s, e, r, e is null);
                continue;
            }

            if (open || (end is { } ce && s <= ce))
            {
                if (e is null) open = true;
                else if (!open && e > end) end = e;
                continue;
            }

            result.Add(new DowntimeInterval(start.Value, end, end is { } x ? Hours(start.Value, x) : null, reason));
            (start, end, reason, open) = (s, e, r, e is null);
        }

        if (start is { } st) result.Add(new DowntimeInterval(st, open ? null : end, !open && end is { } y ? Hours(st, y) : null, reason));
        return result;
    }

    public static decimal Hours(DateTimeOffset start, DateTimeOffset end) => decimal.Round((decimal)(end - start).Ticks / TimeSpan.TicksPerHour, 2, MidpointRounding.AwayFromZero);
}
