using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 13 R1 (FL5, FLT-17, RS-15): disposal blockers and the recorded decisions that clear a clock or an out-of-service episode before an asset
/// of a pack class is disposed. A hold never takes a decision (422 decision_not_allowed): only its certification lifts it. Decisions are
/// immutable rows (app.asset_disposal_decision, no UPDATE or DELETE grant); recording one needs the class dispose verb at the asset's site.
/// </summary>
public sealed class AssetDisposalService(AppDbContext db, AssetService assets, IAssetStructureReader structure, IEnumerable<IDisposalGuard> guards, ClassPackRules rules,
    AssetAccess access, IAuditWriter audit, IRefusalAudit refusals)
{
    public const string RecordType = "asset_disposal_decision";

    /// <summary>The open blockers of the class's guards, each marked whether a recorded decision already covers it.</summary>
    /// <remarks>
    /// Run 14 R5 (F1416, RS clock integrity; RR22): the guards of the ACTION (dispose: disposal_guards; retire: retire_guards) and only the
    /// decisions recorded for that action (for_action, M243), so a kept_open retire decision never decides a later disposal's blocker.
    /// </remarks>
    public async Task<IReadOnlyList<(DisposalBlocker Blocker, Guid? DecisionId)>> BlockersAsync(Guid assetId, ClassPackConfig cfg, CancellationToken ct,
        string forAction = Run14RefrigerantR5Values.ForActionDispose)
    {
        var found = new List<DisposalBlocker>();
        foreach (var g in GuardsFor(cfg, forAction)) found.AddRange(await g.BlockersAsync(assetId, ct));
        var decisions = await db.Set<AssetDisposalDecision>().AsNoTracking().Where(d => d.AssetId == assetId && d.ForAction == forAction).ToListAsync(ct);
        return [.. found.Select(b => (b, decisions.FirstOrDefault(d => d.BlockerKind == b.Kind && d.BlockerId == b.Id)?.Id))];
    }

    /// <summary>Run 14 R5: the guard codes the class runs for the action.</summary>
    public static IReadOnlyList<string> GuardCodes(ClassPackConfig cfg, string forAction) =>
        forAction == Run14RefrigerantR5Values.ForActionRetire ? cfg.RetireGuardCodes : cfg.DisposalGuards;

    /// <summary>Run 14 R5: the registered guards the class runs for the action.</summary>
    internal IEnumerable<IDisposalGuard> GuardsFor(ClassPackConfig cfg, string forAction)
    {
        var codes = GuardCodes(cfg, forAction);
        return guards.Where(g => codes.Contains(g.Code, StringComparer.Ordinal));
    }

    /// <summary>Run 14 R5 (REF-58, spec 5 GET /assets/{id}/retire-blockers): the open retire blockers of the asset, each marked decided or not.</summary>
    public async Task<IReadOnlyList<RetireBlockerView>> RetireBlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, _) = await assets.LoadAsync(assetId, ct); // 404 outside the viewer's sites (the unknown-id body)
        var cfg = await ClassConfigFallback.RetireConfigAsync(db, asset.Id, ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)), ct); // Run 13b R3 (HCF-50)
        if (cfg is null || cfg.RetireGuardCodes.Count == 0) return [];
        return [.. (await BlockersAsync(asset.Id, cfg, ct, Run14RefrigerantR5Values.ForActionRetire))
            .Select(b => new RetireBlockerView(b.Blocker.Kind, b.Blocker.Id, b.Blocker.Label, b.DecisionId is not null, b.Blocker.AcceptsDecision, asset.Id, b.DecisionId))];
    }

    /// <summary>
    /// Run 14 R5 (REF-58, spec 3.8): the retire blockers of every asset a retire changes (the asset and the children it retires) not covered by a
    /// retire decision, and the retire decisions that cover the rest. Read inside the retire transaction after the asset row lock.
    /// </summary>
    internal async Task<(List<RetireBlockerView> Blocking, List<DisposalDecisionView> Decisions)> RetireCheckAsync(IReadOnlyList<Asset> scope, CancellationToken ct)
    {
        var blocking = new List<RetireBlockerView>();
        var decided = new List<DisposalDecisionView>();
        foreach (var a in scope)
        {
            var cfg = await ClassConfigFallback.RetireConfigAsync(db, a.Id, ClassPackRules.Config(await structure.ClassAsync(a.AssetClassId, ct)), ct); // Run 13b R3 (HCF-50)
            if (cfg is null || cfg.RetireGuardCodes.Count == 0) continue;
            var open = await BlockersAsync(a.Id, cfg, ct, Run14RefrigerantR5Values.ForActionRetire);
            blocking.AddRange(open.Where(o => !(o.Blocker.AcceptsDecision && o.DecisionId is not null))
                .Select(o => new RetireBlockerView(o.Blocker.Kind, o.Blocker.Id, o.Blocker.Label, false, o.Blocker.AcceptsDecision, a.Id, null)));
            var ids = open.Where(o => o.DecisionId is not null).Select(o => o.DecisionId!.Value).ToHashSet();
            decided.AddRange((await DecisionsAsync(a.Id, ct)).Where(d => ids.Contains(d.Id)));
        }

        return (blocking, decided);
    }

    /// <summary>Run 14 R5 (spec 3.8, 7): after the retire, the guards of each retired asset end what its retire decisions closed (kept_open stays).</summary>
    internal async Task OnRetiredAsync(IReadOnlyList<Asset> scope, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct)
    {
        foreach (var a in scope)
        {
            var cfg = await ClassConfigFallback.RetireConfigAsync(db, a.Id, ClassPackRules.Config(await structure.ClassAsync(a.AssetClassId, ct)), ct); // Run 13b R3 (HCF-50)
            if (cfg is null || cfg.RetireGuardCodes.Count == 0) continue;
            var mine = decisions.Where(d => d.AssetId == a.Id).ToList();
            foreach (var g in GuardsFor(cfg, Run14RefrigerantR5Values.ForActionRetire)) await g.OnRetiredAsync(a.Id, mine, ct);
        }
    }

    /// <summary>Run 14 R5 (spec 3.8, 7): the refusal of a retire that open blockers stop, audited in its own transaction (assets.retire.blocked).</summary>
    internal Task RetireBlockedAsync(Guid assetId, IReadOnlyList<RetireBlockerView> blockers, CancellationToken ct) =>
        refusals.WriteAsync(new AuditEntry(AssetRetireEvents.RetireBlocked, AssetService.RecordType, assetId, null,
            new { asset_id = assetId, blockers = blockers.Select(b => new { b.Kind, b.Id, b.Label, asset_id = b.AssetId }) }, null), ct);

    public async Task<IReadOnlyList<DisposalDecisionView>> ListAsync(Guid assetId, CancellationToken ct = default)
    {
        await assets.LoadAsync(assetId, ct); // 404 outside the viewer's sites (the same body as an unknown id)
        return await DecisionsAsync(assetId, ct);
    }

    internal async Task<IReadOnlyList<DisposalDecisionView>> DecisionsAsync(Guid assetId, CancellationToken ct) =>
        [.. (await db.Set<AssetDisposalDecision>().AsNoTracking().Where(d => d.AssetId == assetId).OrderBy(d => d.CreatedAt).ToListAsync(ct)).Select(View)];

    public async Task<DisposalDecisionView> RecordAsync(Guid assetId, RecordDisposalDecision req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        var cfg = await ClassConfigFallback.RetireConfigAsync(db, asset.Id, ClassPackRules.Config(await structure.ClassAsync(asset.AssetClassId, ct)), ct) // Run 13b R3 (HCF-50)
                  ?? throw new NotFoundException("Asset");
        await rules.EnsurePersonForActionAsync(asset.Id, "disposal_decision", ct);
        // Run 14 R5 (spec 5, F1419, RS): the decision is for an action (retire or dispose; default dispose, the Run 13 path). The class dispose verb
        // stays required as built, and a retire decision ALSO needs the class's retire verb where the class declares one (never fewer checks)
        var forAction = string.IsNullOrWhiteSpace(req.ForAction) ? Run14RefrigerantR5Values.ForActionDispose : req.ForAction.Trim();
        if (!Run14RefrigerantR5Values.ForActions.Contains(forAction)) throw new ValidationException("forAction", "Choose retire or dispose.");
        var retire = forAction == Run14RefrigerantR5Values.ForActionRetire;
        await rules.EnsureVerbAsync(cfg.DisposeVerb, loc.SiteId, ct);
        if (retire && cfg.RetireVerb is { } rv && rv != cfg.DisposeVerb) await rules.EnsureVerbAsync(rv, loc.SiteId, ct);
        if (asset.Status == AssetStatuses.Disposed) throw new ConflictException("This asset is already disposed; disposed is terminal.");
        if (retire && asset.Status == AssetStatuses.Retired) throw new ConflictException("This asset is already retired.");
        var kind = req.BlockerKind?.Trim();
        if (kind == "hold") throw new CodedException(422, AssetPackClassCodes.DecisionNotAllowed, "A hold is lifted only by its certification record; it takes no disposal decision.");
        // Run 13 fix round 1 (2e): no guard emits an out_of_service_order blocker until R4 (the official order guard), so the kind is refused up front
        if (kind == Run13FleetValues.BlockerOutOfServiceOrder)
            throw new ValidationException("blockerKind", "An out-of-service order takes no disposal decision yet; choose a clock or an out-of-service blocker.");
        // Run 14 R5 (M243): pm_cycle is a blocker kind of the retire guards
        if (kind is not (Run13FleetValues.BlockerClock or Run13FleetValues.BlockerOutOfService or Run14RefrigerantR5Values.BlockerPmCycle))
            throw new ValidationException("blockerKind", "Choose a clock, a PM cycle or an out-of-service blocker.");
        if (req.BlockerId is not { } blockerId) throw new ValidationException("blockerId", "Choose the blocker the decision is for.");
        var decision = req.Decision?.Trim() ?? Run13FleetValues.DecisionClosedWithReason;
        if (!Run14RefrigerantR5Values.Decisions.Contains(decision)) throw new ValidationException("decision", "Choose closed with a reason, ended by an owner change or kept open.");
        // Run 14 R5 (M243 ck_asset_disposal_decision_kept_open): kept_open only for a retire, about a clock or a PM cycle
        if (decision == Run14RefrigerantR5Values.DecisionKeptOpen && !(retire && kind is Run13FleetValues.BlockerClock or Run14RefrigerantR5Values.BlockerPmCycle))
            throw new CodedException(422, AssetPackClassCodes.DecisionNotAllowed, "Only a clock or a PM cycle can be kept open, and only when the asset is retired.");
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length < Run13FleetValues.ReasonMin) throw new ValidationException("reason", $"Give a reason of at least {Run13FleetValues.ReasonMin} characters.");
        if (reason.Length > Run13FleetValues.ReasonMax) throw new ValidationException("reason", $"Keep the reason to {Run13FleetValues.ReasonMax} characters.");
        var open = await BlockersAsync(asset.Id, cfg, ct, forAction);
        if (retire && open.Any(o => o.Blocker.Kind == kind && o.Blocker.Id == blockerId && o.DecisionId is not null)) throw Exists(retire);
        if (!open.Any(o => o.Blocker.Kind == kind && o.Blocker.Id == blockerId && o.Blocker.AcceptsDecision))
            throw new ValidationException("blockerId", "No open blocker of this kind with this id blocks this action on this asset.");
        var row = new AssetDisposalDecision
        {
            OrgId = asset.OrgId, Id = Ids.New(), AssetId = asset.Id, BlockerKind = kind, BlockerId = blockerId, Decision = decision, Reason = reason, DecidedBy = access.ActorId,
            ForAction = forAction,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            throw Exists(retire);
        }

        await db.Entry(row).ReloadAsync(ct); // decided_at is the database clock (column default)
        await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.DisposalDecisionRecorded, RecordType, row.Id, null,
            new { asset_id = asset.Id, blocker_kind = kind, blocker_id = blockerId, decision, decided_at = row.DecidedAt, forAction }, reason, SiteId: loc.SiteId), ct);
        return View(row);
    }

    /// <summary>A second decision for the same blocker and action (Run 14 R5: the retire path answers the coded 409 decision_exists; the dispose path as built).</summary>
    private static DomainException Exists(bool retire) => retire
        ? new CodedException(409, AssetRetireCodes.DecisionExists, "A decision for this blocker is already recorded.")
        : new ConflictException("A decision for this blocker is already recorded.");

    private static DisposalDecisionView View(AssetDisposalDecision d) => new(d.Id, d.AssetId, d.BlockerKind, d.BlockerId, d.Decision, d.Reason, d.DecidedBy, d.DecidedAt, d.ForAction);

    /// <summary>The refusal of a dispose that open blockers stop, audited in its own transaction (assets.disposal.blocked).</summary>
    internal Task BlockedAsync(Guid assetId, IReadOnlyList<DisposalBlocker> blockers, CancellationToken ct) =>
        refusals.WriteAsync(new AuditEntry(AssetPackClassEvents.DisposalBlocked, AssetService.RecordType, assetId, null,
            new { blockers = blockers.Select(b => new { b.Kind, b.Id, b.Label }) }, null), ct);
}

/// <summary>Run 13 R1 (FL5): an asset with a hold that is not cleared cannot be disposed (no decision: the certification lifts the hold).</summary>
public sealed class OpenHoldDisposalGuard(AppDbContext db) : IDisposalGuard
{
    public string Code => "open_hold";

    private sealed record HoldRow(Guid Id, string Label, DateOnly Since);

    public async Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        // the site-local start date by the database (IANA zones; the runtime runs with invariant globalization)
        var rows = await db.Database.SqlQuery<HoldRow>($"""
            SELECT h.id AS "Id", coalesce(v.label, h.reason_code) AS "Label", (h.started_at AT TIME ZONE s.time_zone)::date AS "Since"
            FROM app.hold h
            JOIN app.site s ON s.org_id = h.org_id AND s.id = h.site_id
            LEFT JOIN app.config_list_value v ON v.org_id = h.org_id AND v.id = h.reason_value_id
            WHERE h.target_kind = 'asset' AND h.target_id = {assetId} AND h.state <> 'cleared'
            ORDER BY h.started_at
            """).ToListAsync(ct);
        return [.. rows.Select(r => new DisposalBlocker("hold", r.Id, $"{r.Label}, held since {r.Since:yyyy-MM-dd}", false))];
    }

    public Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>Run 13 R1 (FL5): an asset out of service needs a recorded decision before it is disposed (the episode is the blocker id).</summary>
public sealed class OpenOutOfServiceDisposalGuard(AppDbContext db) : IDisposalGuard
{
    public string Code => "open_out_of_service";

    public async Task<IReadOnlyList<DisposalBlocker>> BlockersAsync(Guid assetId, CancellationToken ct = default)
    {
        var status = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.Status).SingleOrDefaultAsync(ct);
        if (status != AssetStatuses.OutOfService) return [];
        var ev = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId && e.ToStatus == AssetStatuses.OutOfService)
            .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).Select(e => new { e.Id, e.EffectiveAt }).FirstOrDefaultAsync(ct);
        return ev is null ? [] : [new DisposalBlocker("out_of_service", ev.Id, $"Out of service since {ev.EffectiveAt:yyyy-MM-dd}", true)];
    }

    public Task OnDisposedAsync(Guid assetId, IReadOnlyList<DisposalDecisionView> decisions, CancellationToken ct = default) => Task.CompletedTask;
}
