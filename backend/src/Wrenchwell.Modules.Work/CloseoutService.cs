using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;
using S = Wrenchwell.Modules.Work.Contracts.WorkOrderStatuses;
using T = Wrenchwell.Modules.Work.Contracts.WorkOrderTransitions;
using CV = Wrenchwell.Data.Entities.CloseoutValues;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// The closeout forward path (Run 3 R6a: WOM-28, WOM-29, WOM-20, WOM-03 AC2/AC5, WOM-41 AC2, MOB-24, WOM-47 return to service, WOM-18
/// snapshot; Functional Spec Closeout v1 sections 5, 6.1, 6.2, 8, 9.1, 10.1, 11; contract F91-F103). WO12 completion runs only here
/// (V1: the level's required data, the explicit finding, failure data per asset line, the verification mode of spec 6.2, the
/// completer's signature); V2 verify and V3 remote verification apply separation of duties (403 wo_separation_of_duties, reason in
/// words, refusals audited in their own unit of work) and close; V4 returns the order with a reason (signatures superseded, the
/// completer told); V5 closes an order that needs no verification. WO14 (F102) writes, in ONE transaction and in this order: the
/// signature, the closeout round with its whole cost snapshot (F96), the return-to-service status events (sign-off reference) and the
/// close status event, then LAST the single UPDATE of the order (closed, sealed_regulated, closed times, the first close's cost);
/// nothing of the order is written after it (the freeze triggers seal it). Settings are rule data (workorders.closeout).
/// </summary>
public sealed partial class CloseoutService(
    AppDbContext db,
    IAuditWriter audit,
    WorkAccess access,
    IActorContext actor,
    IClock clock,
    WorkOrderService orders,
    SignatureService signatures,
    TimeEntryService time,
    IWorkOrderDowntime assets,
    WorkOrderNotices notices,
    RuleLookup rules,
    WorkSideEffects side,
    FollowUpService followUps,
    ILogger<CloseoutService> log,
    WorkOrderPartRelease partRelease,
    Wrenchwell.Modules.Assets.Contracts.IOutOfServiceService outOfService, // Run 12 R4 (SAF-58-AC5): the asset row lock of a return
    Wrenchwell.Modules.Assets.Contracts.IReturnToServiceGate returnGate, // Run 12 R4 (S38, F529): the return-to-service gate
    IRefusalAudit refusals, // Run 12 R4 (S27): the person-only refusal row in its own unit
    WorkOrderCustomFields customFields, // Run 13 R3 (FL7, FG13): the fields the type requires at closeout
    Wrenchwell.Modules.Scheduling.Contracts.IOverdueRegulatedReader overdue, // Run 13 R3 (FL19, FLT-42): the overdue regulated items of the order's assets
    Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience) // Run 15 R6 (FDA-15, RC4): the release notice when no second person verifies
{
    private const int Conflict = 409;
    private const int Forbidden = 403;
    private const int TextMax = 2000;
    private const int ReasonMax = 1000;
    private const string MeaningCompleted = "completed";
    private const string MeaningVerified = "verified";
    private const string MeaningReturnedToService = "returned_to_service";
    private const string OutcomeFailed = "failed";
    private const string RemoteMethodList = "remote verification method";

    private Guid Me => actor.ActorKind == ActorKind.User ? actor.ActorId : SystemActor.Id;

    // ------------------------------------------------------------------------------------------------ facts

    private sealed record LineFacts(Guid LineId, Guid AssetId, string AssetName, Guid AssetClassId, AssetRisk Risk, bool Failed, bool FailureRequired);

    private sealed record OrderFacts(string Level, bool Planned, bool Episode, bool TypeVerification, bool TypeRegulated, string Mode, string? ModeReason, int RankMax,
        IReadOnlyList<string> VisibleKinds, IReadOnlyList<string> RequiredKinds, IReadOnlyList<LineFacts> Lines)
    {
        public bool FailureRequired => Lines.Any(l => l.FailureRequired);

        /// <summary>Closeout spec 5: the completer signs at EVERY level (simple by default; the 3-tap Confirm on a personal device is that signature).</summary>
        public bool SignatureRequired => true;
    }

    [RuleGoverned]
    private async Task<int> NumberRuleAsync(string key, CancellationToken ct) =>
        (int)((await rules.GetAsync(CloseoutRuleKeys.RuleSet, key, null, ct)).Number ?? throw new InvalidOperationException($"Rule {CloseoutRuleKeys.RuleSet}/{key} is not a number."));

    private Task<bool> CreatorMayVerifyAsync(CancellationToken ct) => rules.BoolAsync(CloseoutRuleKeys.RuleSet, CloseoutRuleKeys.VerifierMayBeCreator, ct);

    /// <summary>The level, the verification mode (spec 6.2, computed now) and the failure requirement per asset line (spec 8.1).</summary>
    [RuleGoverned]
    private async Task<OrderFacts> FactsAsync(WorkOrder w, CancellationToken ct)
    {
        var setting = await orders.TypeSettingAsync(w.TypeId, ct);
        var rows = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                          join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                          join c in db.Set<CriticalityLevel>().AsNoTracking() on a.CriticalityLevelId equals (Guid?)c.Id into cl
                          from c in cl.DefaultIfEmpty()
                          where l.WorkOrderId == w.Id && l.RemovedAt == null
                          orderby l.Sequence
                          select new { l.Id, a.Name, AssetId = a.Id, a.AssetClassId, Safety = a.SafetyCritical || l.AssetSafetySnapshot, Rank = (int?)c.Rank, l.Outcome })
            .ToListAsync(ct);
        var rankMax = await NumberRuleAsync(CloseoutRuleKeys.LowRiskExcludedRankMax, ct);
        var fieldsMax = await NumberRuleAsync(CloseoutRuleKeys.FailureFieldsMax, ct);
        var episode = await OutOfServiceEpisodes.AnyForOrderAsync(db, w.Id, ct);
        var typeVerification = setting?.VerificationRequired ?? false;
        var lines = rows.Select(r => new LineFacts(r.Id, r.AssetId, r.Name, r.AssetClassId, new AssetRisk(r.Safety, r.Rank), r.Outcome == OutcomeFailed,
            FailureRules.Required(w.CloseoutLevel, w.PlannedWork, r.Outcome == OutcomeFailed))).ToList();
        // Run 15 R6 (FDA-15; spec Pack D R6 4.2; PD23): one more input: a live flag of an asset whose class_config_fallback names a release
        // verification setting that is true at the order's site (a protected pack setting, default off) asks for a second person
        var flagVerification = await FlagVerificationAsync(lines.Select(l => l.AssetId), w.SiteId, ct);
        var mode = VerificationRules.Mode(w.CloseoutLevel, w.SafetyFlag, episode, [.. lines.Select(l => l.Risk)], typeVerification || flagVerification, rankMax);
        var reason = VerificationRules.Reason(w.CloseoutLevel, w.SafetyFlag, episode, mode, typeVerification)
                     ?? (flagVerification && mode == VerificationRules.SeparateVerifier ? FlagVerificationReason : null);
        return new OrderFacts(w.CloseoutLevel, w.PlannedWork, episode, typeVerification, setting?.Regulated ?? false, mode,
            reason, rankMax, FailureRules.VisibleKinds(fieldsMax),
            FailureRules.RequiredVisible(fieldsMax), lines);
    }

    private const string SelfCertifyNoticeKey = "self_certify_notice";

    /// <summary>
    /// Run 15 R6 (FDA-15; spec Pack D R6 4.2, RC4 owed item): an order that carries a clean-and-release prompt list (a checklist copy whose pack item
    /// says release_gate) completed with no second person (verification mode none or self_certify, so the flag's release verification setting is
    /// off) raises the notice its asset's live flag names (class_config_fallback.release_verification.self_certify_notice: a content-declared
    /// notification type; no type literal here) to that type's audience (else the site's Administrators), once per closeout round, in this unit of
    /// work, audited workorders.closeout.release_self_certified_noticed. Nothing is sent when no flag names a notice or nobody is told.
    /// </summary>
    private async Task ReleaseSelfCertifiedNoticeAsync(WorkOrder w, WorkOrderCloseout round, OrderFacts f, CancellationToken ct)
    {
        var templates = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id).Select(s => s.SourceTemplateId).Distinct().ToListAsync(ct);
        if (templates.Count == 0 || (await ReleaseGateTemplates.OfAsync(db, templates, ct)).Count == 0) return;
        foreach (var assetId in f.Lines.Select(l => l.AssetId).Distinct())
        {
            if (await FlagConfigFallback.ForAssetAsync(db, assetId, ReleaseVerificationKey, ct, clock.UtcNow) is not { } block) continue;
            if (Wrenchwell.Data.JsonText.StringOrNull(Wrenchwell.Data.JsonText.Member(block.Fallback, ReleaseVerificationKey), SelfCertifyNoticeKey) is not { Length: > 0 } type) continue; // FX16-38
            var asset = f.Lines.First(l => l.AssetId == assetId).AssetName;
            var sent = await audience.SendAsync(type.Trim(), w.SiteId, new Dictionary<string, string>
            {
                ["number"] = w.Number, ["title"] = w.Title, ["asset"] = asset, ["mode"] = round.VerificationMode, ["text"] = "release recorded without a second person",
            }, WorkEntityTypes.WorkOrder, w.Id, $"release_self_certified:{round.Id:N}", null, ct);
            if (sent.Count == 0) return;
            await audit.WriteAsync(new AuditEntry(WorkR15Events.ReleaseSelfCertifiedNoticed, WorkEntityTypes.WorkOrder, w.Id, null,
                new
                {
                    work_order_id = w.Id, number = w.Number, round_id = round.Id, verification_mode = round.VerificationMode, asset_id = assetId, flag = block.FlagCode,
                    notice_type = type.Trim(), audience_count = sent.Count, fallback = sent.Fallback, completed_by = round.CompletedBy,
                }, round.SelfCertReason, SiteId: w.SiteId), ct);
            return; // one notice per round
        }
    }

    /// <summary>Run 15 R6 (FDA-15): the reason stored when only the release verification setting of an asset's flag asks for a second person.</summary>
    internal const string FlagVerificationReason = "The release setting of a flag on this asset requires a second person.";

    private const string ReleaseVerificationKey = "release_verification";
    private const string SettingKey = "setting_key";

    /// <summary>
    /// Run 15 R6 (FDA-15; spec Pack D R6 4.2): true when a live flag of one of the order's assets names (class_config_fallback.release_verification)
    /// a pack setting whose value in force at the order's site today is true. Data only: the flag, its pack and the setting key come from the
    /// content in force; no pack literal here.
    /// </summary>
    private async Task<bool> FlagVerificationAsync(IEnumerable<Guid> assetIds, Guid siteId, CancellationToken ct)
    {
        DateOnly? day = null;
        foreach (var assetId in assetIds.Distinct())
        {
            if (await FlagConfigFallback.ForAssetAsync(db, assetId, ReleaseVerificationKey, ct, clock.UtcNow) is not { } block) continue;
            if (Wrenchwell.Data.JsonText.StringOrNull(Wrenchwell.Data.JsonText.Member(block.Fallback, ReleaseVerificationKey), SettingKey) is not { Length: > 0 } key) continue; // FX16-38
            day ??= await R5Reads.LocalDateAsync(db, siteId, clock.UtcNow, ct);
            if ((await PackSettingReads.ResolveAsync(db, block.PackCode, siteId, key, day.Value, ct)).Bool) return true;
        }

        return false;
    }

    private static bool WhatWasDoneRequired(string level) => level != CloseoutLevels.Routine;

    private async Task<List<WorkOrderCloseout>> RoundsAsync(Guid workOrderId, bool track, CancellationToken ct)
    {
        var q = track ? db.Set<WorkOrderCloseout>() : db.Set<WorkOrderCloseout>().AsNoTracking();
        return await q.Where(c => c.WorkOrderId == workOrderId).OrderBy(c => c.RoundNo).ToListAsync(ct);
    }

    private static WorkOrderCloseout? Live(IEnumerable<WorkOrderCloseout> rounds) =>
        rounds.Where(r => r.State is not (CV.StateReturned or CV.StateSuperseded)).OrderByDescending(r => r.RoundNo).FirstOrDefault();

    // ------------------------------------------------------------------------------------------------ GET /closeout (H3)

    public async Task<CloseoutView> ViewAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        var f = await FactsAsync(w, ct);
        var rounds = await RoundsAsync(w.Id, false, ct);
        var current = Live(rounds);
        var open = w.Status is S.InProgress or S.Approved or S.Planned or S.Scheduled;
        var mode = current?.VerificationMode ?? f.Mode;

        var missing = new List<CloseoutMissingItem>();
        var blockers = new List<string>();
        var threeTap = false;
        if (open)
        {
            var (steps, _) = await orders.PendingRequiredStepsAsync(w.Id, ct);
            missing.AddRange(StepItems(steps));
            missing.AddRange(FailureItems(f, new Dictionary<Guid, FailurePick>()));
            if (WhatWasDoneRequired(f.Level)) missing.Add(new CloseoutMissingItem("what_was_done", "whatWasDone", null, "What was done is missing."));
            if (f.Mode == VerificationRules.SelfCertify) missing.Add(new CloseoutMissingItem("self_cert_reason", "selfCertReason", null, "Self-certification reason needed."));
            if (f.SignatureRequired) missing.Add(new CloseoutMissingItem("signature", "signature", null, "Signature needed"));
            if (f.Mode == VerificationRules.SeparateVerifier) missing.Add(new CloseoutMissingItem("verification", null, null, "Verification by a different person"));
            missing.AddRange(await CustomFieldItemsAsync(w, ct)); // Run 13 R3 (FL7, FG13)
            var ack = w.Status != S.InProgress && await orders.GateNeedsAcknowledgementAsync(w, ct);
            var facts = new ThreeTapFacts(f.Level, f.Planned, f.Mode != VerificationRules.None, await orders.RequiredValueStepEmptyAsync(w.Id, ct), ack);
            blockers = [.. ThreeTap.Blockers(facts)];
            threeTap = blockers.Count == 0;
        }

        var awaiting = w.Status == S.Completed && current?.State == CV.StateAwaitingVerification;
        var hasVerify = await access.HasForSiteAsync(Areas.WorkOrders, Actions.Verify, w.SiteId, ct);
        var hasRemote = await access.HasForSiteAsync(Areas.WorkOrders, Actions.VerifyRemote, w.SiteId, ct);
        var mayVerify = false;
        var mayRemote = false;
        VerifyRefusalView? refusal = null;
        List<VerifierCandidateView>? verifiers = null;
        if (awaiting && (hasVerify || hasRemote) && !access.IsSystem)
        {
            var ctx = await SeparationContextAsync(w, current!, ct);
            var mine = Check(ctx, Me, await DelegationsOfAsync(Me, ct), await HeldQualificationsAsync(Me, ct));
            if (!mine.Allowed) refusal = new VerifyRefusalView(mine.Code!, mine.Reason!);
            mayVerify = hasVerify && mine.Allowed;
            verifiers = await CandidatesAsync(w, ctx, ct);
            mayRemote = hasRemote && mine.Allowed && !verifiers.Any(v => v.Eligible && v.UserId != Me);
        }

        var mayComplete = open && await orders.MayCompleteAsync(w, ct);
        var mayClose = w.Status == S.Completed && current?.State is CV.StateRecorded or CV.StateCertified
                       && await access.HasForSiteAsync(Areas.WorkOrders, Actions.Close, w.SiteId, ct);
        var episodes = await OpenEpisodesAsync(w, f, ct);
        var views = await RoundViewsAsync(rounds, ct);
        // Run 13 R3 (FL19, FLT-42 AC1, AC4): the overdue regulated items of the order's assets, evaluated now (no placeholder text)
        var overdueItems = new List<Wrenchwell.Modules.Scheduling.Contracts.OverdueRegulatedItem>();
        foreach (var line in f.Lines.Select(l => l.AssetId).Distinct()) overdueItems.AddRange(await overdue.ForAssetAsync(line, ct));
        var overdueText = overdueItems.Count == 0 ? null : string.Join("; ", overdueItems.Select(i => $"{i.Name}, due {i.DueLocalDate:yyyy-MM-dd}, {i.DaysOverdue} days overdue"));
        return new CloseoutView(w.Id, w.Status, current is null ? null : views.Single(v => v.Id == current.Id), views, f.Level, open && f.FailureRequired,
            [.. f.Lines.Where(l => l.FailureRequired).Select(l => l.LineId)], f.VisibleKinds, f.RequiredKinds, mode, current?.VerificationReason ?? f.ModeReason,
            open ? f.SignatureRequired : current?.CompleterSignatureId is not null, missing, threeTap, blockers, mayComplete, mayVerify, mayRemote,
            awaiting && hasVerify, mayClose, refusal, verifiers, episodes, overdueText, w.RowVersion, overdueItems);
    }

    /// <summary>
    /// Run 13 R3 (FL7, FG13; FLT-19 AC1, AC4): the custom fields the order's type requires at closeout with no value, each a missing item of kind
    /// custom_field naming the field (a requirement limited to a pack class applies only to an order on an asset of that class). A disclosed
    /// behaviour change: a required-at-closeout field an organization configured is enforced from this build.
    /// </summary>
    private async Task<IEnumerable<CloseoutMissingItem>> CustomFieldItemsAsync(WorkOrder w, CancellationToken ct) =>
        (await customFields.MissingAsync(w.TypeId, w.Id, [], [CustomFieldRequiredAt.Closeout], ct))
        .Select(m => new CloseoutMissingItem("custom_field", $"customValues.{m.Id}", null, $"{m.Label} is missing."));

    private static IEnumerable<CloseoutMissingItem> StepItems(IReadOnlyList<StepSnapshot> steps) =>
        steps.GroupBy(s => s.Label).Select(g => new CloseoutMissingItem("step", null, g.First().WorkOrderAssetId, $"Record the step \"{g.Key}\"."));

    private static IEnumerable<CloseoutMissingItem> FailureItems(OrderFacts f, IReadOnlyDictionary<Guid, FailurePick> picks)
    {
        foreach (var line in f.Lines.Where(l => l.FailureRequired))
        {
            var pick = picks.GetValueOrDefault(line.LineId) ?? new FailurePick(null, null, null, null, null, null);
            foreach (var kind in FailureRules.Missing(pick, f.RequiredKinds))
            {
                yield return new CloseoutMissingItem("failure_required", Prop(kind) + "Id", line.LineId, $"{FailureRules.Label(kind)} is missing for {line.AssetName}.");
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ V1 complete (WO12)

    /// <summary>
    /// Run 8 W5a (MOB-05-AC2, D25, R8-31, OfflineSync spec 8; K8-101 (2)): a closeout replayed from a device (it carries the client
    /// operation id and the device's occurredAt) for an order whose permit had already expired at that time writes exactly one
    /// workorders.permit.expired_offline on the permit (permit_id, work_order_id, expires_at, occurred_at). Never blocks: safety and permits may
    /// block starting work, never closing finished work (domain rule 5). No flag when a permit that was not cancelled covered the time.
    /// </summary>
    private async Task FlagPermitExpiredOfflineAsync(WorkOrder w, DateTimeOffset occurred, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(actor.ClientOperationKey)) return; // the offline replay path only
        var permits = await db.Set<WorkOrderPermit>().AsNoTracking()
            .Where(p => p.WorkOrderId == w.Id && p.Status != SignatureValues.PermitCancelled && p.IssuedAt <= occurred)
            .Select(p => new { p.Id, p.ExpiresAt }).ToListAsync(ct);
        if (permits.Count == 0 || permits.Any(p => p.ExpiresAt > occurred)) return;
        var lapsed = permits.OrderByDescending(p => p.ExpiresAt).First();
        await audit.WriteAsync(new AuditEntry(SignatureEvents.PermitExpiredOffline, SignatureEntityTypes.Permit, lapsed.Id, null,
            new { permit_id = lapsed.Id, work_order_id = w.Id, number = w.Number, expires_at = lapsed.ExpiresAt, occurred_at = occurred },
            "The work was closed offline after the permit had expired", SiteId: w.SiteId), ct);
        log.LogWarning("Work order {WorkOrderId} was closed offline after permit {PermitId} expired", w.Id, lapsed.Id);
    }

    public async Task<CloseoutResult> CompleteAsync(Guid workOrderId, CompleteCloseoutRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct, track: true);
        if (!await orders.MayCompleteAsync(w, ct)) throw new ForbiddenException("Only the people working on this order, or a supervisor, can complete it.");
        if (S.IsSealed(w.Status)) throw new CodedException(Conflict, WorkOrderCodes.Sealed, "This work order is closed, cancelled or declined and cannot be completed again.");
        if (w.Status == S.Completed) throw new CodedException(Conflict, WorkOrderCodes.InvalidTransition, "This work order is already completed.");
        var startFirst = w.Status != S.InProgress;
        if (startFirst && await orders.ImplicitStartRefusalAsync(w, ct) is { } notReady) throw new CodedException(Conflict, WorkOrderCodes.InvalidTransition, notReady);

        // R4a C10 / IN1: a pending inspection step keeps its own refusal (409 inspection_incomplete naming the steps)
        var (steps, inspection) = await orders.PendingRequiredStepsAsync(w.Id, ct);
        if (inspection) await orders.EnsureStepsCompleteForCloseoutAsync(w, ct);

        var f = await FactsAsync(w, ct);
        var errors = new Dictionary<string, string[]>();
        var finding = req.Finding?.Trim();
        if (finding is not (CV.FindingNothingFound or CV.FindingFound)) errors["finding"] = ["Choose the finding: nothing found, or found something."];
        var whatWasDone = WorkOrderService.Clean(req.WhatWasDone);
        if (whatWasDone is { Length: > TextMax }) errors["whatWasDone"] = [$"Keep what was done to {TextMax} characters."];
        var note = WorkOrderService.Clean(req.CompletionNote);
        if (note is { Length: > TextMax }) errors["completionNote"] = [$"Keep the note to {TextMax} characters."];
        var selfCert = f.Mode == VerificationRules.SelfCertify ? WorkOrderService.Clean(req.SelfCertReason) : null;
        if (f.Mode == VerificationRules.SelfCertify && selfCert is null) errors["selfCertReason"] = ["Give the reason you certify this low-risk repair yourself."];
        if (selfCert is { Length: > ReasonMax }) errors["selfCertReason"] = [$"Keep the reason to {ReasonMax} characters."];
        var lateReason = WorkOrderService.Clean(req.LateReason);
        if (lateReason is { Length: > ReasonMax }) errors["lateReason"] = [$"Keep the reason to {ReasonMax} characters."];
        if (f.SignatureRequired && req.Signature is null) errors["signature"] = ["Signature needed: sign to complete."];
        var picks = await FailurePicksAsync(f, req.AssetFailures ?? [], errors, ct);
        // Run 4 R3 PMS-16 (spec 7.9): an order of a PM cycle needs the explicit finding (no default; "nothing" is a value, never a blank)
        string? pmFinding = null, pmFindingNote = null;
        if (w.PmCycleId is not null)
        {
            pmFinding = WorkOrderService.Clean(req.PmFinding);
            if (pmFinding is null) throw new CodedException(422, Wrenchwell.Modules.Scheduling.Contracts.SchedulingCodes.FindingRequired, "Choose the PM finding: nothing found, minor or major.");
            if (!PmFindings.All.Contains(pmFinding, StringComparer.Ordinal)) errors["pmFinding"] = ["Choose nothing found, minor or major."];
            pmFindingNote = WorkOrderService.Clean(req.PmFindingNote);
            if (pmFindingNote is { Length: > TextMax }) errors["pmFindingNote"] = [$"Keep the finding note to {TextMax} characters."];
        }

        if (errors.Count > 0) throw new ValidationException(errors);

        // spec 2(4): the refusal lists every missing item in words; nothing is stored
        var missing = new List<CloseoutMissingItem>();
        missing.AddRange(StepItems(steps));
        var failureMissing = FailureItems(f, picks.ToDictionary(p => p.Key, p => p.Value.Pick)).ToList();
        missing.AddRange(failureMissing);
        if (WhatWasDoneRequired(f.Level) && whatWasDone is null) missing.Add(new CloseoutMissingItem("what_was_done", "whatWasDone", null, "What was done is missing."));
        missing.AddRange(await CustomFieldItemsAsync(w, ct)); // Run 13 R3 (FL7, FG13, FLT-19 AC1, AC4): a field the type requires at closeout is enforced
        if (missing.Count > 0)
        {
            var onlyFailure = missing.Count == failureMissing.Count;
            throw new CodedException(Conflict, onlyFailure ? CloseoutCodes.FailureRequired : CloseoutCodes.CloseoutMissing,
                "Complete these first: " + string.Join(" ", missing.Select(m => m.Message)),
                new Dictionary<string, object?> { ["missing"] = missing });
        }

        var (occurred, late, lateWhy) = await orders.StepTimingAsync(req.OccurredAt, lateReason, ct);
        var now = clock.UtcNow;

        // Gate 4 CR-1 (F156): the completer's factors are checked BEFORE the first write of this unit of work, so a wrong credential is
        // recorded in its own unit while this request holds no audit-chain lock; the signature is written below from this result
        var roundId = Ids.New();
        var verified = req.Signature is { } given
            ? await signatures.PreVerifyAsync(w, SignatureValues.SubjectWorkOrderCloseout, roundId, SignatureValues.RoleCompleter, MeaningCompleted, given, ct)
            : null;
        // Run 12 R4c (D-5): self-certification closes and returns the order's out-of-service assets, so the gate runs before the first write
        // Run 13 Gate 4 code review round 1 (CR1-3): the FLT-42 warn-mode reason rides in the request; the warned returns are answered at the end
        var overdueDecisions = f.Mode == VerificationRules.SelfCertify && verified is not null ? await EnsureEpisodeReturnGatesAsync(w, req.OverdueRegulatedReason, ct) : [];

        // the writes: implicit start (F99), earlier rounds superseded (V6), failure data, WO12, inspection records, the round, the signature
        if (startFirst) await orders.ImplicitStartAsync(w, ct);
        var rounds = await RoundsAsync(w.Id, true, ct);
        await SupersedeRoundsAsync(w, rounds, now, ct);
        var recordedFailure = await WriteFailuresAsync(picks, ct);
        var stepPayload = new Dictionary<string, object?> { ["finding"] = finding, ["verification_mode"] = f.Mode };
        if (pmFinding is not null) stepPayload["pm_finding"] = pmFinding;
        await orders.CommitCloseoutStepAsync(w, T.Complete, S.Completed, occurred, late, lateWhy, null, stepPayload, ct, pmFinding, pmFindingNote);
        await orders.RecordInspectionsAtAsync(w, occurred, late, lateWhy, ct);

        var round = new WorkOrderCloseout
        {
            Id = roundId, WorkOrderId = w.Id, RoundNo = rounds.Count == 0 ? 1 : rounds.Max(r => r.RoundNo) + 1, Level = f.Level, CompletedBy = Me, CompletedAt = occurred,
            CompletedRecordedAt = now, LateEntry = late, LateReason = late ? lateWhy : null, Finding = finding!, WhatWasDone = whatWasDone, CompletionNote = note,
            VerificationMode = f.Mode, VerificationReason = f.ModeReason, SelfCertReason = selfCert,
            State = f.Mode switch
            {
                VerificationRules.None => CV.StateRecorded,
                VerificationRules.SelfCertify => CV.StateCertified,
                _ => CV.StateAwaitingVerification,
            },
        };
        db.Add(round);
        await db.SaveChangesAsync(ct);
        Signature? completerSignature = null;
        if (verified is not null)
        {
            completerSignature = await signatures.SignForCloseoutAsync(w, verified, Content(w, round), ct);
            round.CompleterSignatureId = completerSignature.Id;
            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry(CloseoutEvents.Recorded, CloseoutEntityTypes.Closeout, round.Id, null,
            new
            {
                work_order_id = w.Id, number = w.Number, round_no = round.RoundNo, level = round.Level, finding = round.Finding, verification_mode = round.VerificationMode,
                verification_reason = round.VerificationReason, state = round.State, self_cert_reason = selfCert, completer_signature_id = round.CompleterSignatureId,
                occurred_at = occurred, late_entry = late,
            }, selfCert ?? lateWhy, SiteId: w.SiteId), ct);
        // Run 8 W5a (MOB-05-AC2, D25, K8-101 (2)): an offline-replayed closeout that happened after the order's permit expired is APPLIED and FLAGGED
        if (req.OccurredAt is not null) await FlagPermitExpiredOfflineAsync(w, occurred, ct);
        if (recordedFailure.Count > 0)
        {
            await audit.WriteAsync(new AuditEntry(CloseoutEvents.FailureRecorded, WorkEntityTypes.WorkOrder, w.Id, null,
                new { number = w.Number, round_id = round.Id, lines = recordedFailure }, null, SiteId: w.SiteId), ct);
        }

        var episodes = await OpenEpisodesAsync(w, f, ct);
        if (f.Mode != VerificationRules.SelfCertify && episodes.Any(e => e.ThisOrder))
        {
            await audit.WriteAsync(new AuditEntry(CloseoutEvents.ReturnPending, WorkEntityTypes.WorkOrder, w.Id, null,
                new { number = w.Number, round_id = round.Id, asset_ids = episodes.Where(e => e.ThisOrder).Select(e => e.AssetId).ToArray() }, null, SiteId: w.SiteId), ct);
        }

        if (round.State == CV.StateAwaitingVerification) await NotifyVerifiersAsync(w, round, ct);
        // Run 15 R6 (FDA-15; spec Pack D R6 4.2, RC4): a release completed with no second person tells the audience the flag's content names
        if (round.VerificationMode is VerificationRules.None or VerificationRules.SelfCertify) await ReleaseSelfCertifiedNoticeAsync(w, round, f, ct);
        log.LogInformation("Work order {WorkOrderId} completed (round {Round}, mode {Mode})", w.Id, round.RoundNo, round.VerificationMode);

        // F93: self-certification is the sign-off: the system closes the certified record in the same unit of work (the technician is the audited actor)
        if (round.State == CV.StateCertified) await CloseRoundAsync(w, round, completerSignature?.Id, f, ct);
        foreach (var d in overdueDecisions) await returnGate.AnswerOverdueAsync(d, ct); // CR1-3: the warned return's event and notice, same unit

        // R6b F116 (spec 10.2): "Needs more work" creates the follow-up once the completion is confirmed, in the same unit of work
        var followUp = req.FollowUp is { } fu ? (await followUps.CreateAsync(w.Id, fu, ct)).View : null;
        // Run 4 R3 PMS-16 AC3: a major PM finding creates exactly ONE corrective follow-up through the creation routine (idempotent per PM order;
        // created as the system actor so the completer's own create rights never block closing finished work, domain rule 5)
        if (pmFinding == PmFindings.Major && followUp is null
            && !await db.Set<WorkOrder>().AnyAsync(x => x.ParentWorkOrderId == w.Id && x.Source == WorkOrderSources.FollowUp, ct))
        {
            followUp = await orders.AsSystemAsync(async () => (await followUps.CreateAsync(w.Id, new CreateFollowUpRequest(null, null, pmFindingNote, null), ct)).View);
        }

        return new CloseoutResult((await RoundViewsAsync([round], ct))[0], await orders.ViewOfAsync(w, ct), [], followUp);
    }

    private sealed record PickedLine(LineFacts Line, FailurePick Pick, AssetFailureInput Input);

    private static string Prop(string kind) => kind switch
    {
        FailureRules.ObservedFailure => "observedFailure",
        FailureRules.Cause => "cause",
        FailureRules.Mechanism => "mechanism",
        FailureRules.FailedComponent => "failedComponent",
        FailureRules.HowDetected => "howDetected",
        _ => "remedy",
    };

    private static string? OtherText(AssetFailureInput i, string kind) => kind switch
    {
        FailureRules.ObservedFailure => i.ObservedFailureOtherText,
        FailureRules.Cause => i.CauseOtherText,
        FailureRules.Mechanism => i.MechanismOtherText,
        FailureRules.FailedComponent => i.FailedComponentOtherText,
        FailureRules.HowDetected => i.HowDetectedOtherText,
        _ => i.RemedyOtherText,
    };

    /// <summary>
    /// The failure data sent per asset line (F97, spec 8.4): each code of the organization, of its own kind, active (a retired code is
    /// refused for new picks), generic or of the line's asset class; "Other" text only with the "other" code, required with it, at most
    /// 200 characters; the failure time or "Unknown", never both.
    /// </summary>
    private async Task<Dictionary<Guid, PickedLine>> FailurePicksAsync(OrderFacts f, IReadOnlyList<AssetFailureInput> inputs, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var result = new Dictionary<Guid, PickedLine>();
        if (inputs.Count == 0) return result;
        var ids = inputs.SelectMany(i => new[] { i.ObservedFailureId, i.CauseId, i.MechanismId, i.FailedComponentId, i.HowDetectedId, i.RemedyId })
            .Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var codes = await db.Set<FailureCode>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var now = clock.UtcNow;
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var at = $"assetFailures[{i}]";
            var line = input.LineId is { } lid ? f.Lines.FirstOrDefault(l => l.LineId == lid) : null;
            if (line is null)
            {
                errors[$"{at}.lineId"] = ["Choose an asset line of this work order."];
                continue;
            }

            var pick = new FailurePick(input.ObservedFailureId, input.CauseId, input.MechanismId, input.FailedComponentId, input.HowDetectedId, input.RemedyId);
            foreach (var kind in FailureRules.Kinds)
            {
                var id = FailureRules.Of(pick, kind);
                var text = OtherText(input, kind);
                var field = $"{at}.{Prop(kind)}";
                if (id is { } codeId)
                {
                    if (!codes.TryGetValue(codeId, out var code) || code.Kind != kind || (code.AssetClassId is { } cls && cls != line.AssetClassId))
                    {
                        errors[field + "Id"] = [$"Choose a {FailureRules.Label(kind).ToLowerInvariant()} from the list."];
                    }
                    else if (!code.Active)
                    {
                        errors[field + "Id"] = [$"\"{code.Label}\" is retired. Choose another {FailureRules.Label(kind).ToLowerInvariant()}."];
                    }
                    else if (code.Code == FailureRules.OtherCode && string.IsNullOrWhiteSpace(text))
                    {
                        errors[field + "OtherText"] = ["Describe the other value."];
                    }
                    else if (code.Code != FailureRules.OtherCode && !string.IsNullOrWhiteSpace(text))
                    {
                        errors[field + "OtherText"] = ["Free text goes only with \"Other\"."];
                    }
                }
                else if (!string.IsNullOrWhiteSpace(text))
                {
                    errors[field + "OtherText"] = ["Free text goes only with \"Other\"."];
                }

                if (!FailureRules.OtherTextWithinCap(text?.Trim())) errors[field + "OtherText"] = [$"Keep the text to {FailureRules.OtherTextMax} characters."];
            }

            if (input.FailureOccurredAt is { } occurredAt && occurredAt > now) errors[$"{at}.failureOccurredAt"] = ["The failure time cannot be in the future."];
            if (input.FailureOccurredAt is not null && input.FailureTimeUnknown == true) errors[$"{at}.failureTimeUnknown"] = ["Give the failure time or mark it unknown, not both."];
            result[line.LineId] = new PickedLine(line, pick, input);
        }

        return result;
    }

    /// <summary>Writes the failure data on the asset lines (sealed with the order later); returns the lines that carry any failure code.</summary>
    private async Task<List<Guid>> WriteFailuresAsync(Dictionary<Guid, PickedLine> picks, CancellationToken ct)
    {
        var written = new List<Guid>();
        if (picks.Count == 0) return written;
        var ids = picks.Keys.ToList();
        var rows = await db.Set<WorkOrderAsset>().Where(l => ids.Contains(l.Id)).ToListAsync(ct);
        foreach (var row in rows)
        {
            var p = picks[row.Id];
            static string? Other(string? t) => WorkOrderService.Clean(t);
            row.ObservedFailureId = p.Pick.ObservedFailureId;
            row.CauseId = p.Pick.CauseId;
            row.MechanismId = p.Pick.MechanismId;
            row.FailedComponentId = p.Pick.FailedComponentId;
            row.HowDetectedId = p.Pick.HowDetectedId;
            row.RemedyId = p.Pick.RemedyId;
            row.ObservedFailureOtherText = Other(p.Input.ObservedFailureOtherText);
            row.CauseOtherText = Other(p.Input.CauseOtherText);
            row.MechanismOtherText = Other(p.Input.MechanismOtherText);
            row.FailedComponentOtherText = Other(p.Input.FailedComponentOtherText);
            row.HowDetectedOtherText = Other(p.Input.HowDetectedOtherText);
            row.RemedyOtherText = Other(p.Input.RemedyOtherText);
            if (p.Input.FailureOccurredAt is { } at)
            {
                row.FailureOccurredAt = at.ToUniversalTime();
                row.FailureTimeUnknown = false;
            }
            else if (p.Input.FailureTimeUnknown == true)
            {
                row.FailureOccurredAt = null;
                row.FailureTimeUnknown = true;
            }

            if (FailureRules.Kinds.Any(k => FailureRules.Of(p.Pick, k) is not null)) written.Add(row.Id);
        }

        await db.SaveChangesAsync(ct);
        return written;
    }

    /// <summary>V6: every earlier round still live or returned is superseded (never erased), with its signatures.</summary>
    private async Task SupersedeRoundsAsync(WorkOrder w, List<WorkOrderCloseout> rounds, DateTimeOffset now, CancellationToken ct)
    {
        var earlier = rounds.Where(r => r.State != CV.StateSuperseded).ToList();
        if (earlier.Count == 0) return;
        foreach (var r in earlier)
        {
            r.State = CV.StateSuperseded;
            r.SupersededAt = now;
        }

        await db.SaveChangesAsync(ct);
        var ids = earlier.Select(r => r.Id).ToList();
        var sigs = await db.Set<Signature>().Where(s => s.SubjectType == SignatureValues.SubjectWorkOrderCloseout && ids.Contains(s.SubjectId)).ToListAsync(ct);
        await signatures.SupersedeAsync(w, sigs, "A new completion round superseded this one.", ct);
        foreach (var r in earlier)
        {
            await audit.WriteAsync(new AuditEntry(CloseoutEvents.Superseded, CloseoutEntityTypes.Closeout, r.Id, null,
                new { work_order_id = w.Id, number = w.Number, round_no = r.RoundNo, superseded_at = now }, null, SiteId: w.SiteId), ct);
        }
    }

    private static JsonObject Content(WorkOrder w, WorkOrderCloseout r) => new()
    {
        ["workOrderId"] = w.Id.ToString(), ["number"] = w.Number, ["roundId"] = r.Id.ToString(), ["roundNo"] = r.RoundNo, ["level"] = r.Level, ["finding"] = r.Finding,
        ["whatWasDone"] = r.WhatWasDone, ["completionNote"] = r.CompletionNote, ["completedBy"] = r.CompletedBy.ToString(),
        ["completedAt"] = r.CompletedAt.ToUniversalTime().ToString("O"), ["verificationMode"] = r.VerificationMode, ["selfCertReason"] = r.SelfCertReason,
    };

    private async Task NotifyVerifiersAsync(WorkOrder w, WorkOrderCloseout round, CancellationToken ct)
    {
        var to = (await notices.UsersWithAsync(Areas.WorkOrders, Actions.Verify, w.SiteId, ct)).Where(u => u != Me).ToList();
        if (to.Count == 0) return;
        await notices.TimeEntryNoticeAsync(w, CloseoutNotices.AwaitingVerification, to, $"{round.Id:N}", false, ct);
    }

    // ------------------------------------------------------------------------------------------------ V2 verify, V3 remote

    public async Task<WorkOrderView> VerifyAsync(Guid workOrderId, VerifyCloseoutRequest req, CancellationToken ct = default)
    {
        var (w, round) = await AwaitingAsync(workOrderId, Actions.Verify, "You cannot verify work orders at this site.", req.RowVersion, ct);
        var verdict = await EnsureSeparationAsync(w, round, ct);
        if (req.Signature is null) throw new ValidationException("signature", "Sign to verify and close.");
        // Gate 4 CR-1 (F156): checked before this unit writes anything (nothing above writes audit), then signed
        var verified = await signatures.PreVerifyAsync(w, SignatureValues.SubjectWorkOrderCloseout, round.Id, SignatureValues.RoleVerifier, MeaningVerified, req.Signature, ct);
        var overdueDecisions = await EnsureEpisodeReturnGatesAsync(w, req.OverdueRegulatedReason, ct); // Run 12 R4c (D-5): the return-to-service gate before the first write of the verify (CR1-3: with the warn-mode reason)
        var sig = await signatures.SignForCloseoutAsync(w, verified, Content(w, round), ct);
        var now = clock.UtcNow;
        round.State = CV.StateVerified;
        round.VerifierUserId = Me;
        round.VerifierSignatureId = sig.Id;
        round.VerifiedAt = now;
        round.VerifiedRecordedAt = now;
        round.ExceptionKind = verdict.ExceptionKind;
        await VerifiedAuditAsync(w, round, CloseoutEvents.Verified, null, ct);
        await CloseRoundAsync(w, round, sig.Id, await FactsAsync(w, ct), ct);
        foreach (var d in overdueDecisions) await returnGate.AnswerOverdueAsync(d, ct); // CR1-3: the warned return's event and notice, same unit
        return await orders.ViewOfAsync(w, ct);
    }

    public async Task<WorkOrderView> VerifyRemoteAsync(Guid workOrderId, VerifyRemoteRequest req, CancellationToken ct = default)
    {
        var (w, round) = await AwaitingAsync(workOrderId, Actions.VerifyRemote, "You cannot verify work orders remotely at this site.", req.RowVersion, ct);
        var errors = new Dictionary<string, string[]>();
        var method = await RemoteMethodAsync(req.Method, ct);
        if (method is null) errors["method"] = ["Choose how you verified: phone, video, message or in person."];
        var reason = WorkOrderService.Clean(req.Reason);
        if (reason is null) errors["reason"] = ["Give the reason for verifying remotely."];
        else if (reason.Length > ReasonMax) errors["reason"] = [$"Keep the reason to {ReasonMax} characters."];
        var now = clock.UtcNow;
        var at = req.At?.ToUniversalTime() ?? now;
        // Run 4 R1b CO-2 (CSE-16, fork K23, RS): the entered time lies between the completion and now (+ the clock tolerance); outside it is
        // refused, never clamped, and the refused attempt is audited in its own unit of work; the server time of record is VerifiedRecordedAt
        // the same clock-skew tolerance applies at both ends (a client clock a little behind the server is not a back-dated entry)
        if (at > now.AddMinutes(TimeToleranceMinutes) || at < round.CompletedAt.AddMinutes(-TimeToleranceMinutes))
        {
            var zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == w.SiteId).Select(x => x.TimeZone).SingleAsync(ct);
            var tz = SiteDateMath.ResolveZone(zone);
            string Local(DateTimeOffset i) => TimeZoneInfo.ConvertTime(i, tz).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var range = $"between {Local(round.CompletedAt.AddMinutes(-TimeToleranceMinutes))} and {Local(now.AddMinutes(TimeToleranceMinutes))} ({zone})";
            errors["at"] = [at > now ? $"The time cannot be in the future. Enter a time {range}." : $"The time cannot be before the work was completed. Enter a time {range}."];
            var me = Me;
            await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CloseoutEvents.VerificationRefused, WorkEntityTypes.WorkOrder, w.Id, null,
                new { number = w.Number, round_id = round.Id, code = CloseoutCodes.RemoteTimeOutOfRange, verified_by_user_id = me, entered_at = at, completed_at = round.CompletedAt },
                "Remote verification time outside the allowed range", SiteId: w.SiteId), ct), ct);
        }

        if (req.Signature is null) errors["signature"] = ["Sign to verify and close."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var verdict = await EnsureSeparationAsync(w, round, ct);
        // V3: only when no other eligible verifier exists at the order's site (the screen lists who was considered and why not)
        var ctx = await SeparationContextAsync(w, round, ct);
        if ((await CandidatesAsync(w, ctx, ct)).Any(v => v.Eligible && v.UserId != Me))
        {
            throw new CodedException(Conflict, CloseoutCodes.VerifierAvailable,
                "Another eligible verifier is available at this site, so remote verification does not apply. Ask them to verify on site.");
        }

        // Gate 4 CR-1 (F156): checked before this unit writes anything (nothing above writes audit), then signed
        var verified = await signatures.PreVerifyAsync(w, SignatureValues.SubjectWorkOrderCloseout, round.Id, SignatureValues.RoleVerifier, MeaningVerified, req.Signature!, ct);
        var overdueDecisions = await EnsureEpisodeReturnGatesAsync(w, req.OverdueRegulatedReason, ct); // Run 12 R4c (D-5): the return-to-service gate before the first write of the remote verify (CR1-3: with the warn-mode reason)
        var sig = await signatures.SignForCloseoutAsync(w, verified, Content(w, round), ct);
        round.VerificationMode = VerificationRules.RemoteOnCall;
        round.State = CV.StateRemoteVerified;
        round.VerifierUserId = Me;
        round.VerifierSignatureId = sig.Id;
        round.VerifiedAt = now;
        round.VerifiedRecordedAt = now;
        round.RemoteMethodId = method!.Id;
        round.RemoteAt = at;
        round.ExceptionKind = verdict.ExceptionKind;
        await VerifiedAuditAsync(w, round, CloseoutEvents.VerifiedRemote, reason, ct, method.Code);
        await CloseRoundAsync(w, round, sig.Id, await FactsAsync(w, ct), ct);
        foreach (var d in overdueDecisions) await returnGate.AnswerOverdueAsync(d, ct); // CR1-3: the warned return's event and notice, same unit
        return await orders.ViewOfAsync(w, ct);
    }

    private const int TimeToleranceMinutes = 2;

    private async Task<ConfigListValue?> RemoteMethodAsync(string? method, CancellationToken ct)
    {
        var text = method?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        var values = await (from v in db.Set<ConfigListValue>().AsNoTracking()
                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                            where l.OwningArea == WorkOrderLists.Area && l.NameNormalized == RemoteMethodList && v.Active
                            select v).ToListAsync(ct);
        return values.FirstOrDefault(v => string.Equals(v.Code, text, StringComparison.OrdinalIgnoreCase) || string.Equals(v.Label, text, StringComparison.OrdinalIgnoreCase)
                                          || v.Id.ToString() == text);
    }

    private async Task VerifiedAuditAsync(WorkOrder w, WorkOrderCloseout round, string closeoutEvent, string? reason, CancellationToken ct, string? method = null)
    {
        // Run 7 FND-R7-6: the audit writer redacts any member with a "verifier" segment, so who verified and which signature were stored as
        // "[redacted]"; the keys are named verified_by_* (earlier rows keep the redacted form; the closeout round row itself always held both)
        var payload = new Dictionary<string, object?>
        {
            ["work_order_id"] = w.Id, ["number"] = w.Number, ["round_id"] = round.Id, ["round_no"] = round.RoundNo, ["verified_by_user_id"] = round.VerifierUserId,
            ["verified_by_signature_id"] = round.VerifierSignatureId, ["verified_at"] = round.VerifiedAt, ["exception_kind"] = round.ExceptionKind,
            ["verification_mode"] = round.VerificationMode, ["remote_method"] = method, ["remote_at"] = round.RemoteAt,
        };
        var why = reason ?? (round.ExceptionKind is not null ? "Creator verifying under the configured exception (creator_may_verify)" : null);
        await audit.WriteAsync(new AuditEntry(closeoutEvent, CloseoutEntityTypes.Closeout, round.Id, new { state = CV.StateAwaitingVerification }, payload, why, SiteId: w.SiteId), ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.WorkOrderVerified, WorkEntityTypes.WorkOrder, w.Id, null, payload, why, SiteId: w.SiteId), ct);
    }

    /// <summary>The order and its live round awaiting verification: 404 scope, 403 permission, 412 row version, 409 when nothing awaits verification.</summary>
    private async Task<(WorkOrder W, WorkOrderCloseout Round)> AwaitingAsync(Guid workOrderId, string action, string message, int? rowVersion, CancellationToken ct)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, action, w.SiteId, message, ct);
        if (actor.ActorKind != ActorKind.User) throw new ForbiddenException("Only a person can verify.");
        if (rowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await orders.ViewOfAsync(w, ct));
        var round = Live(await RoundsAsync(w.Id, true, ct));
        if (w.Status != S.Completed || round is not { State: CV.StateAwaitingVerification })
        {
            throw new CodedException(Conflict, CloseoutCodes.NotAwaitingVerification, "This work order is not awaiting verification.");
        }

        return (w, round);
    }

    // ------------------------------------------------------------------------------------------------ separation of duties (spec 6.2, F92)

    private sealed record SeparationContext(DoerFacts Facts, bool CreatorMayVerify, IReadOnlyDictionary<Guid, string> Required);

    private async Task<SeparationContext> SeparationContextAsync(WorkOrder w, WorkOrderCloseout? round, CancellationToken ct)
    {
        var timeUsers = await db.Set<TimeEntry>().AsNoTracking().Where(e => e.WorkOrderId == w.Id).Select(e => e.UserId).Distinct().ToListAsync(ct);
        var stepUsers = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == w.Id && s.CompletedBy != null).Select(s => s.CompletedBy!.Value).Distinct().ToListAsync(ct);
        var assignees = await db.Set<WorkOrderAssignment>().AsNoTracking().Where(a => a.WorkOrderId == w.Id && a.AssigneeUserId != null)
            .Select(a => a.AssigneeUserId!.Value).Distinct().ToListAsync(ct);
        var starters = await db.Set<WorkOrderStatusEvent>().AsNoTracking().Where(e => e.WorkOrderId == w.Id && e.Transition == T.Start && e.ActorUserId != null)
            .OrderByDescending(e => e.RecordedAt).Select(e => e.ActorUserId!.Value).ToListAsync(ct);
        var completers = await db.Set<WorkOrderCloseout>().AsNoTracking().Where(c => c.WorkOrderId == w.Id).Select(c => c.CompletedBy).Distinct().ToListAsync(ct);
        var required = await orders.RequiredQualificationIdsAsync(w, ct);
        var names = required.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Set<QualificationType>().AsNoTracking().Where(t => required.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var facts = new DoerFacts(round?.CompletedBy, w.CreatedBy, timeUsers, stepUsers, [.. assignees, .. starters.Skip(1), .. completers.Where(c => c != round?.CompletedBy)],
            starters.Count > 0 ? starters[0] : null);
        return new SeparationContext(facts, await CreatorMayVerifyAsync(ct), names);
    }

    private static SeparationVerdict Check(SeparationContext ctx, Guid user, IReadOnlyCollection<LiveDelegation> delegations, IReadOnlyCollection<Guid> held) =>
        SeparationOfDuties.Check(user, ctx.Facts, ctx.CreatorMayVerify, delegations, ctx.Required, held);

    /// <summary>F92: the live delegations whose delegate is the user (looked up directly, also when the delegation is not used).</summary>
    private async Task<List<LiveDelegation>> DelegationsOfAsync(Guid user, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var today = await BusinessDate.DateOfAsync(db, now, ct);
        return await db.Set<Delegation>().AsNoTracking()
            .Where(d => d.DelegateId == user && (d.RevokedAt == null || d.RevokedAt > now) && d.StartsOn <= today && d.EndsOn >= today)
            .Select(d => new LiveDelegation(d.DelegatorId, d.DelegateId)).ToListAsync(ct);
    }

    /// <summary>The qualification types the user holds now (not revoked, not expired).</summary>
    private async Task<List<Guid>> HeldQualificationsAsync(Guid user, CancellationToken ct)
    {
        var today = await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
        return await db.Set<Qualification>().AsNoTracking()
            .Where(q => q.UserId == user && (q.Status == "valid" || q.Status == "expired") && (q.ExpiresOn == null || q.ExpiresOn >= today))
            .Select(q => q.QualificationTypeId).Distinct().ToListAsync(ct);
    }

    /// <summary>The caller's separation check; a refusal is audited (verification_refused) in its own unit of work and answers 403 with the reason in words.</summary>
    private async Task<SeparationVerdict> EnsureSeparationAsync(WorkOrder w, WorkOrderCloseout? round, CancellationToken ct)
    {
        var ctx = await SeparationContextAsync(w, round, ct);
        var verdict = Check(ctx, Me, await DelegationsOfAsync(Me, ct), await HeldQualificationsAsync(Me, ct));
        if (verdict.Allowed) return verdict;
        var me = Me;
        await side.RunAsync(sp => sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(CloseoutEvents.VerificationRefused, WorkEntityTypes.WorkOrder, w.Id, null,
            new { number = w.Number, round_id = round?.Id, code = verdict.Code, verified_by_user_id = me }, verdict.Reason, SiteId: w.SiteId), ct), ct);
        log.LogInformation("Verification of work order {WorkOrderId} refused ({Code})", w.Id, verdict.Code);
        throw new CodedException(Forbidden, verdict.Code!, verdict.Reason!, new Dictionary<string, object?> { ["reason"] = verdict.Reason });
    }

    /// <summary>The verify holders at the order's site and whether each may verify (spec 13 "who may"; shown to verify holders only).</summary>
    private async Task<List<VerifierCandidateView>> CandidatesAsync(WorkOrder w, SeparationContext ctx, CancellationToken ct)
    {
        var users = await notices.UsersWithAsync(Areas.WorkOrders, Actions.Verify, w.SiteId, ct);
        var names = await orders.NamesAsync(users, ct);
        var result = new List<VerifierCandidateView>();
        foreach (var u in users)
        {
            var v = Check(ctx, u, await DelegationsOfAsync(u, ct), await HeldQualificationsAsync(u, ct));
            result.Add(new VerifierCandidateView(u, names.GetValueOrDefault(u, string.Empty), v.Allowed, v.Allowed ? null : Third(v.Reason)));
        }

        return [.. result.OrderBy(r => r.Name, StringComparer.Ordinal)];
    }

    /// <summary>A refusal reason about someone else ("You ..." becomes "They ...").</summary>
    private static string? Third(string? reason) => reason is null ? null
        : reason.Replace("You are ", "They are ", StringComparison.Ordinal).Replace("You hold", "They hold", StringComparison.Ordinal)
            .Replace("You need", "They need", StringComparison.Ordinal).Replace("You ", "They ", StringComparison.Ordinal).Replace(", so you ", ", so they ", StringComparison.Ordinal)
            .Replace("you are", "they are", StringComparison.Ordinal);

    // ------------------------------------------------------------------------------------------------ V4 return, V5 close

    public async Task<WorkOrderView> ReturnAsync(Guid workOrderId, ReturnCloseoutRequest req, CancellationToken ct = default)
    {
        var reason = WorkOrderService.Clean(req.Reason);
        var w0 = await orders.VisibleOrderAsync(workOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Verify, w0.SiteId, "You cannot return work orders at this site.", ct);
        if (reason is null) throw new ValidationException("reason", "Give the reason for returning the work to the technician.");
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        var (w, round) = await AwaitingAsync(workOrderId, Actions.Verify, "You cannot return work orders at this site.", req.RowVersion, ct);
        var now = clock.UtcNow;
        round.State = CV.StateReturned;
        round.ReturnReason = reason;
        round.ReturnedBy = Me;
        round.ReturnedAt = now;
        await db.SaveChangesAsync(ct);
        var sigs = await db.Set<Signature>().Where(s => s.SubjectType == SignatureValues.SubjectWorkOrderCloseout && s.SubjectId == round.Id).ToListAsync(ct);
        await signatures.SupersedeAsync(w, sigs, "Returned to the technician: " + reason, ct);
        await orders.CommitCloseoutStepAsync(w, T.Return, S.InProgress, now, false, null, reason, new Dictionary<string, object?> { ["round_id"] = round.Id }, ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.Returned, CloseoutEntityTypes.Closeout, round.Id, new { state = CV.StateAwaitingVerification },
            new { work_order_id = w.Id, number = w.Number, round_no = round.RoundNo, state = round.State, returned_by = Me, returned_at = now }, reason, SiteId: w.SiteId), ct);
        var person = (await orders.NamesAsync([Me], ct)).GetValueOrDefault(Me, string.Empty);
        await notices.TimeEntryNoticeAsync(w, CloseoutNotices.Returned, [round.CompletedBy], $"{round.Id:N}", false, ct, ("person", person), ("reason", reason));
        log.LogInformation("Work order {WorkOrderId} returned to the technician (round {Round})", w.Id, round.RoundNo);
        return await orders.ViewOfAsync(w, ct);
    }

    public async Task<WorkOrderView> CloseAsync(Guid workOrderId, CloseWorkOrderRequest req, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct, track: true);
        await access.EnsureAsync(Areas.WorkOrders, Actions.Close, w.SiteId, "You cannot close work orders at this site.", ct);
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != w.RowVersion) throw new ConcurrencyException(await orders.ViewOfAsync(w, ct));
        var round = Live(await RoundsAsync(w.Id, true, ct));
        if (w.Status != S.Completed || round is null) throw new CodedException(Conflict, WorkOrderCodes.InvalidTransition, "Only a completed work order can be closed.");
        if (round.State == CV.StateAwaitingVerification)
        {
            throw new CodedException(Conflict, CloseoutCodes.VerificationRequired, "This work order awaits verification by a different person before it closes.");
        }

        await CloseRoundAsync(w, round, null, await FactsAsync(w, ct), ct);
        return await orders.ViewOfAsync(w, ct);
    }

    /// <summary>
    /// WO14 (F102 write order, M041 item 2): the round's cost snapshot (F96) first, then the return-to-service events of this order's
    /// open episodes with the sign-off, then LAST the one UPDATE of the order with its status event (closed, sealed_regulated F91,
    /// closed times, the first close's cost). The seal audit follows (audit rows are not part of the order).
    /// </summary>
    private async Task CloseRoundAsync(WorkOrder w, WorkOrderCloseout round, Guid? signoff, OrderFacts f, CancellationToken ct)
    {
        // Run 5 R2 (spec 9.5): unissued catalogue lines release their reservations before the cost snapshot and the seal
        await partRelease.ReleaseForCloseAsync(w, ct);
        var now = clock.UtcNow;
        var cost = await RollupAsync(w.Id, ct);
        round.LaborCost = cost.LaborUsd;
        round.PartsCost = cost.PartsUsd;
        round.OtherCost = cost.OtherUsd;
        round.TotalCost = cost.TotalUsd;
        round.Currency = cost.Currency;
        round.IncompleteCost = cost.IncompleteCost;
        round.RateMissingCount = cost.EntriesWithoutRate;
        round.CostFrozenAt = now;
        await db.SaveChangesAsync(ct);

        if (signoff is { } s) await ReturnEpisodesAsync(w, s, ct);

        var regulated = f.Level == CloseoutLevels.RegulatedInspection || f.TypeRegulated;
        w.SealedRegulated = regulated;
        w.FirstClosedAt ??= now;
        w.LastClosedAt = now;
        var first = w.CostFrozenAt is null;
        if (first)
        {
            // INV-14 / WOM-31 AC4 groundwork: the order keeps the FIRST close's cost; later rounds keep theirs on the round
            w.LaborCost = cost.LaborUsd;
            w.PartsCost = cost.PartsUsd;
            w.OtherCost = cost.OtherUsd;
            w.TotalCost = cost.TotalUsd;
            w.CostFrozenAt = now;
        }

        await orders.CommitCloseoutStepAsync(w, T.Close, S.Closed, now, false, null, null,
            new Dictionary<string, object?> { ["round_id"] = round.Id, ["sealed_regulated"] = regulated, ["verification_mode"] = round.VerificationMode }, ct);
        await audit.WriteAsync(new AuditEntry(CloseoutEvents.WorkOrderSealed, WorkEntityTypes.WorkOrder, w.Id, null,
            new
            {
                number = w.Number, round_id = round.Id, sealed_regulated = regulated, labor_cost = round.LaborCost, parts_cost = round.PartsCost, other_cost = round.OtherCost,
                total_cost = round.TotalCost, currency = round.Currency, incomplete_cost = round.IncompleteCost, cost_frozen_at = now, order_cost_written = first,
            }, null, SiteId: w.SiteId), ct);
        log.LogInformation("Work order {WorkOrderId} closed and sealed (round {Round}, regulated {Regulated})", w.Id, round.RoundNo, regulated);
    }

    // ------------------------------------------------------------------------------------------------ out of service (spec 10.1, F101)

    private async Task<List<OutOfServiceEpisodeView>> OpenEpisodesAsync(WorkOrder w, OrderFacts f, CancellationToken ct)
    {
        var result = new List<OutOfServiceEpisodeView>();
        foreach (var line in f.Lines.DistinctBy(l => l.AssetId))
        {
            if (await OutOfServiceEpisodes.OpenOrderAsync(db, line.AssetId, ct) is not { } order) continue;
            result.Add(new OutOfServiceEpisodeView(line.AssetId, line.AssetName, order == Guid.Empty ? null : order, order == w.Id, VerificationRules.IsLowRisk(line.Risk, f.RankMax)));
        }

        return result;
    }

    /// <summary>OS3 at V2/V3/self-certification: every asset whose open episode belongs to this order returns to service with the sign-off.</summary>
    private async Task ReturnEpisodesAsync(WorkOrder w, Guid signoff, CancellationToken ct)
    {
        var assetIds = await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.WorkOrderId == w.Id).Select(l => l.AssetId).Distinct().ToListAsync(ct);
        foreach (var assetId in assetIds)
        {
            if (await OutOfServiceEpisodes.OpenOrderAsync(db, assetId, ct) != w.Id) continue;
            var result = await assets.RecordAsync(new WorkOrderStatusChange(assetId, w.Id, false, null, null, null, OutOfServiceEpisodes.Source, signoff), ct);
            await audit.WriteAsync(new AuditEntry(CloseoutEvents.ReturnedToService, WorkEntityTypes.WorkOrder, w.Id, null,
                new { number = w.Number, asset_id = assetId, status_event_id = result.EventId, signoff_ref = signoff }, null, SiteId: w.SiteId), ct);
        }
    }

    // ------------------------------------------------------------------------------------------------ cost (WOM-18, F96)

    private async Task<CostRollupResult> RollupAsync(Guid workOrderId, CancellationToken ct)
    {
        var labor = await time.LaborLinesAsync(workOrderId, ct);
        var other = await db.Set<WorkOrderOtherCost>().AsNoTracking().Where(o => o.WorkOrderId == workOrderId).Select(o => o.AmountUsd).ToListAsync(ct);
        // Run 5 R3 (RS11, K219): used, issued and returned lines carry the parts cost when every one of them has a cost and the cutover has passed
        var used = await db.Set<WorkOrderPartLine>().AsNoTracking()
            .Where(p => p.WorkOrderId == workOrderId && (p.State == "used" || p.State == "issued" || p.State == "returned"))
            .Select(p => new { p.PartId, p.Source, p.LineCostUsd, p.Quantity, p.UnitCostUsd, p.IssuedQuantity, p.ReturnedQuantity }).ToListAsync(ct);
        var costs = used.Where(p => p.PartId == null || p.IssuedQuantity > p.ReturnedQuantity || p.Source == "direct")
            .Select(p => p.PartId != null || p.Source == "direct" ? p.LineCostUsd : PartLineRules.LineCost(p.Quantity, p.UnitCostUsd)).ToList();
        return CostRollup.Compute(labor.Select(l => l.Line), costs, await PartsCostEligibleAsync(ct), other);
    }

    /// <summary>Rule inventory.costing parts_cost_cutover (orchestrator default 2026-11-07T00:00:00Z, to confirm): parts count from that instant on.</summary>
    private Task<bool> PartsCostEligibleAsync(CancellationToken ct) => PartsCostCutover.EligibleAsync(rules, clock, ct);

    /// <summary>GET /work-orders/{id}/cost: work_orders.view_costs at the site (403 otherwise); the frozen snapshot of a closed order, the live roll-up otherwise.</summary>
    public async Task<WorkOrderCostView> CostAsync(Guid workOrderId, CancellationToken ct = default)
    {
        var w = await orders.VisibleOrderAsync(workOrderId, ct);
        await access.EnsureAsync(Areas.WorkOrders, Actions.ViewCosts, w.SiteId, "You cannot see work order costs at this site.", ct);
        var labor = await time.LaborLinesAsync(w.Id, ct);
        var lines = labor.Select(l => new CostLineView(l.Id, l.UserId, l.Line.Hours, l.Line.RateSnapshotUsd, CostRollup.LineCost(l.Line))).ToList();
        var frozen = w.Status == S.Closed
            ? await db.Set<WorkOrderCloseout>().AsNoTracking().Where(c => c.WorkOrderId == w.Id && c.CostFrozenAt != null).OrderByDescending(c => c.RoundNo).FirstOrDefaultAsync(ct)
            : null;
        if (frozen is { LaborCost: { } fl, OtherCost: { } fo, TotalCost: { } ft })
        {
            return new WorkOrderCostView(w.Id, fl, frozen.PartsCost, CostRollup.PartsNotAvailable, fo, ft, frozen.Currency, frozen.RateMissingCount ?? lines.Count(l => l.Cost is null),
                frozen.IncompleteCost, false, CostRollup.PartsNotIncluded, lines, true, frozen.CostFrozenAt);
        }

        var r = await RollupAsync(w.Id, ct);
        return new WorkOrderCostView(w.Id, r.LaborUsd, r.PartsUsd, CostRollup.PartsNotAvailable, r.OtherUsd, r.TotalUsd, r.Currency, r.EntriesWithoutRate, r.IncompleteCost,
            r.PartsIncluded, CostRollup.PartsNotIncluded, lines, false, null);
    }

    // ------------------------------------------------------------------------------------------------ views

    private async Task<List<CloseoutRoundView>> RoundViewsAsync(IReadOnlyList<WorkOrderCloseout> rounds, CancellationToken ct)
    {
        if (rounds.Count == 0) return [];
        var names = await orders.NamesAsync(rounds.Select(r => r.CompletedBy).Concat(rounds.Where(r => r.VerifierUserId != null).Select(r => r.VerifierUserId!.Value)), ct);
        var methodIds = rounds.Where(r => r.RemoteMethodId != null).Select(r => r.RemoteMethodId!.Value).Distinct().ToList();
        var methods = methodIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Set<ConfigListValue>().AsNoTracking().Where(v => methodIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var failures = await AssetFailuresAsync(rounds[0].WorkOrderId, ct);
        var sigIds = rounds.Where(r => r.CompleterSignatureId != null).Select(r => r.CompleterSignatureId!.Value).ToList();
        var sigs = sigIds.Count == 0 ? new Dictionary<Guid, CloseoutSignatureView>()
            : await db.Set<Signature>().AsNoTracking().Where(x => sigIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => new CloseoutSignatureView(x.Id, x.SignerName, x.MeaningLabel, x.SignedAt, x.State), ct);
        return [.. rounds.Select(r => new CloseoutRoundView(r.Id, r.RoundNo, r.Level, r.Finding, r.WhatWasDone, r.CompletionNote, r.VerificationMode, r.VerificationReason,
            r.State, r.CompletedBy, names.GetValueOrDefault(r.CompletedBy), r.CompletedAt, r.SelfCertReason, r.ExceptionKind, r.RemoteMethodId,
            r.RemoteMethodId is { } m ? methods.GetValueOrDefault(m) : null, r.RemoteAt, r.VerifierUserId, r.VerifierUserId is { } v ? names.GetValueOrDefault(v) : null,
            r.VerifiedAt, r.ReturnReason, r.SupersededAt, r.LateEntry, r.LateReason, failures,
            r.CompleterSignatureId is { } sid ? sigs.GetValueOrDefault(sid) : null))];
    }

    /// <summary>The failure data of the order's live asset lines that carry any (ids, labels and "Other" texts; spec 8.2).</summary>
    private async Task<List<CloseoutAssetFailureView>> AssetFailuresAsync(Guid workOrderId, CancellationToken ct)
    {
        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == workOrderId && l.RemovedAt == null
                           orderby l.Sequence
                           select new { Line = l, a.Name }).ToListAsync(ct);
        var ids = lines.SelectMany(x => new[] { x.Line.ObservedFailureId, x.Line.CauseId, x.Line.MechanismId, x.Line.FailedComponentId, x.Line.HowDetectedId, x.Line.RemedyId })
            .Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        var labels = ids.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Set<FailureCode>().AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Label, ct);
        string? L(Guid? id) => id is { } g ? labels.GetValueOrDefault(g) : null;
        // only the lines that carry failure data (a routine completion has none: an empty list, never empty rows)
        return [.. lines.Where(x => x.Line.ObservedFailureId != null || x.Line.CauseId != null || x.Line.MechanismId != null || x.Line.FailedComponentId != null
                                    || x.Line.HowDetectedId != null || x.Line.RemedyId != null).Select(x =>
        {
            var l = x.Line;
            return new CloseoutAssetFailureView(l.Id, l.AssetId, x.Name, l.ObservedFailureId, L(l.ObservedFailureId), l.ObservedFailureOtherText, l.CauseId, L(l.CauseId),
                l.CauseOtherText, l.MechanismId, L(l.MechanismId), l.MechanismOtherText, l.FailedComponentId, L(l.FailedComponentId), l.FailedComponentOtherText,
                l.HowDetectedId, L(l.HowDetectedId), l.HowDetectedOtherText, l.RemedyId, L(l.RemedyId), l.RemedyOtherText, l.FailureOccurredAt, l.FailureTimeUnknown);
        })];
    }
}

/// <summary>
/// Rule inventory.costing parts_cost_cutover (orchestrator default 2026-11-07T00:00:00Z, to confirm): live parts cost counts from that instant
/// on. Gate 4 review R4: the ONE eligibility rule of the order cost (CloseoutService) and the project roll-up (ProjectService), so the two
/// figures are computed one way.
/// </summary>
public static class PartsCostCutover
{
    public static async Task<bool> EligibleAsync(RuleLookup rules, IClock clock, CancellationToken ct)
    {
        var v = await rules.TryGetAsync("inventory.costing", "parts_cost_cutover", null, ct);
        var text = v?.Text ?? (v?.Json is { Length: > 0 } j ? System.Text.Json.JsonSerializer.Deserialize<string>(j) : null);
        return text is not null && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var cutover)
               && clock.UtcNow >= cutover;
    }
}
