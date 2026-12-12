using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// The KPI definition library and settings (RPT-08, RPT-13; contract section 5; Addendum D4, A4). A version's parameters are immutable once
/// saved: a change is a NEW draft (reports.administer) approved by a DIFFERENT person (reports.approve), effective from today or later in the
/// organization zone, audited in the same transaction. Approval supersedes the version it replaces in the same unit of work (K282: the
/// replaced version is superseded at approval and its effective_to bounds its use). A wrong draft is withdrawn (drafter or administer) or
/// rejected (an approver other than the drafter), never edited (K283).
/// </summary>
public sealed class KpiLibraryService(AppDbContext db, ReportAccess gate, KpiStore store, KpiRag rag, IAuditWriter audit, IClock clock, INotifier notifier,
    IAccessEvaluator evaluator, KpiSnapshotService snapshots, ILogger<KpiLibraryService> log) : IKpiLibrary
{
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Withdraw = "withdraw";
    public const string YouDrafted = "You drafted this version";
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    private const int ChangeReasonMin = 5;
    private const int CitationMax = 300;

    /// <summary>The four settings of RPT-13 (each a parameter set of its owning KPI; changed through the same draft and approval).</summary>
    public static readonly IReadOnlyList<(string Key, string Code)> Settings =
    [
        ("overdue_rule", KpiCodes.OverdueCount), ("schedule_compliance_basis", KpiCodes.ScheduleCompliance), ("downtime_cost_source", KpiCodes.DowntimeCost),
        ("slow_mover_days", KpiCodes.SlowMovers),
    ];

    // ------------------------------------------------------------------------------------------------ reads

    public Task<ReportAccessView> AccessAsync(CancellationToken ct) => gate.DecisionAsync(ct);

    public async Task<IReadOnlyList<KpiListItem>> ListAsync(string? family, bool pending, CancellationToken ct) =>
        (await ListWithDefinitionsAsync(family, pending, ct)).Items;

    /// <summary>
    /// Run 7 CO-R7-17 (F10): the list and the definitions it was built from (one definitions query), so the KPI API list needs no second read.
    /// The definitions are internal (their compute key is not part of any public response).
    /// </summary>
    internal async Task<(IReadOnlyList<KpiListItem> Items, IReadOnlyList<KpiDefinition> Definitions)> ListWithDefinitionsAsync(string? family, bool pending, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var today = await store.OrgTodayAsync(ct);
        var all = await store.DefinitionsAsync(ct);
        var defs = all;
        if (!string.IsNullOrWhiteSpace(family)) defs = [.. defs.Where(d => d.Family == family.Trim())];
        var versions = await store.AllVersionsAsync(ct);
        var drafts = versions.Values.Select(KpiStore.Draft).Where(v => v is not null).ToList();
        var names = await store.NamesAsync(drafts.Select(v => (Guid?)v!.CreatedBy), ct);
        var targets = await db.Set<KpiTarget>().AsNoTracking().Where(t => t.SiteId == null && t.EffectiveFrom <= today && (t.EffectiveTo == null || t.EffectiveTo >= today))
            .ToListAsync(ct);
        var bounds = await store.BoundsAsync(ct);
        var result = new List<KpiListItem>();
        foreach (var d in defs)
        {
            var vs = versions.GetValueOrDefault(d.Id) ?? [];
            var draft = KpiStore.Draft(vs);
            if (pending && draft is null) continue;
            var current = KpiStore.InForce(vs, today);
            var target = targets.Where(t => t.KpiDefinitionId == d.Id).OrderByDescending(t => t.EffectiveFrom).FirstOrDefault();
            var formula = KpiComputeRegistry.Find(d.ComputeKey);
            var computed = KpiComputeRegistry.IsComputed(d.ComputeKey);
            var scope = formula is null ? null : await ScopeOrNullAsync(formula, ct);
            // only a KPI with a calculator has snapshots (the job and recompute need one); no source verb at any site = no figure
            var latest = computed && scope is not null ? await snapshots.LatestAsync(d, scope, vs, ct) : null;
            var hide = formula is not null && formula.Params.Any(x => x.Cost) && scope?.CostAllowed != true ? formula : null;
            // CSE-R6-01 (K290): a cost KPI's target value is a cost figure: no target without the cost right (also with no source verb at all)
            if (KpiCostRule.NeedsCost(d, formula is null || current is null ? null : store.StoredParameters(formula, current)) && scope?.CostAllowed != true) target = null;
            result.Add(new KpiListItem(d.Code, d.Name, d.Family, d.Unit, d.Direction, d.Grain, d.NeedsCost, computed, Current(current, hide),
                draft is null ? null : new KpiPendingView(draft.VersionNo, draft.CreatedBy, names.GetValueOrDefault(draft.CreatedBy), draft.CreatedAt, draft.EffectiveFrom),
                target is null ? null : await TargetSummaryAsync(d, target, ct), Schema(formula, bounds, current, scope?.CostAllowed == true), latest));
        }

        return (result, all);
    }

    public async Task<KpiDefinitionView> GetAsync(string code, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var (d, formula) = await store.DefinitionAsync(code, ct);
        var vs = await store.VersionsAsync(d.Id, ct);
        var today = await store.OrgTodayAsync(ct);
        var hide = await HideOfAsync(formula, ct);
        var views = await VersionViewsAsync(vs, hide, ct);
        var inForce = KpiStore.InForce(vs, today);
        var costAllowed = (await ScopeOrNullAsync(formula, ct))?.CostAllowed == true;
        return new KpiDefinitionView(d.Code, d.Name, d.Family, d.Unit, d.Direction, d.Grain, d.NeedsCost, KpiComputeRegistry.IsComputed(d.ComputeKey), d.SourceNote,
            formula.Source.Area, formula.Source.Verb, Current(inForce, hide), views, Schema(formula, await store.BoundsAsync(ct), inForce, costAllowed));
    }

    public async Task<KpiTextView> PreviewAsync(string code, KpiPreviewBody body, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var (d, formula) = await store.DefinitionAsync(code, ct);
        var (hide, raw) = await GuardCostAsync(formula, await store.VersionsAsync(d.Id, ct), body.Parameters, ct);
        var (p, text) = await store.ValidateAndBuildAsync(formula, raw, ct);
        return hide is null ? text : formula.Build(p, new KpiTextContext(null, HideCost: true));
    }

    public async Task<IReadOnlyList<KpiSettingView>> SettingsAsync(CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var today = await store.OrgTodayAsync(ct);
        var result = new List<KpiSettingView>();
        foreach (var (key, code) in Settings)
        {
            var def = await db.Set<KpiDefinition>().AsNoTracking().FirstOrDefaultAsync(d => d.Code == code, ct);
            if (def is null) continue;
            var formula = KpiComputeRegistry.Find(def.ComputeKey);
            // a cost parameter (cost.downtime flat_usd_per_hour) is ABSENT from the parameters and the text without the cost right, never 0
            var hideCost = formula is not null && formula.Params.Any(p => p.Cost) && (await ScopeOrNullAsync(formula, ct))?.CostAllowed != true;
            var vs = await store.VersionsAsync(def.Id, ct);
            var inForce = KpiStore.InForce(vs, today);
            // the pending change: the open draft, else an approved version that takes effect later (it is pending until its date)
            var pendingRow = KpiStore.Draft(vs) ?? vs.Where(v => v.Status == Run6ReportingValues.VersionApproved && v.EffectiveFrom > today).OrderBy(v => v.EffectiveFrom).FirstOrDefault();
            var names = await store.NamesAsync([pendingRow?.CreatedBy], ct);
            result.Add(new KpiSettingView(key, code, inForce is null ? null : Setting(inForce, null, hideCost ? formula : null),
                pendingRow is null ? null : Setting(pendingRow, names.GetValueOrDefault(pendingRow.CreatedBy), hideCost ? formula : null)));
        }

        return result;
    }

    public async Task<KpiVersionInForce?> InForceAsync(string code, DateOnly date, CancellationToken ct = default)
    {
        var def = await db.Set<KpiDefinition>().AsNoTracking().FirstOrDefaultAsync(d => d.Code == code, ct);
        if (def is null) return null;
        var v = KpiStore.InForce(await store.VersionsAsync(def.Id, ct), date);
        return v is null ? null : new KpiVersionInForce(code, v.VersionNo, v.EffectiveFrom, v.EffectiveTo, v.FormulaText, v.InclusionRules, v.TimeBasis, Json(v.Parameters));
    }

    // ------------------------------------------------------------------------------------------------ writes (KV1, KV3, KV4, KV5)

    public async Task<KpiVersionView> DraftAsync(string code, KpiDraftBody body, CancellationToken ct)
    {
        var (d, formula) = await store.DefinitionAsync(code, ct);
        var vs = await store.VersionsAsync(d.Id, ct);
        if (KpiStore.Draft(vs) is not null) throw new CodedException(409, ReportingErrors.KpiDraftExists, "This KPI already has a draft version. Approve, reject or withdraw it first.");
        var (hide, raw) = await GuardCostAsync(formula, vs, body.Parameters, ct);
        var (p, text) = await store.ValidateAndBuildAsync(formula, raw, ct);
        var today = await store.OrgTodayAsync(ct);
        // CO-R7-11 (CSE-R6-25): a day is closed only once it has ended at the furthest-ahead site; that site's today is still open
        var openFrom = await store.LatestSiteTodayAsync(ct);
        if (body.EffectiveFrom is not { } from || from < openFrom)
            throw new CodedException(422, ReportingErrors.KpiEffectiveDatePast, "A new version takes effect today or later, never on a past date.",
                Errors("effectiveFrom", "Choose today or a later date."));
        var reason = Clean(body.ChangeReason);
        if (reason is null || reason.Length < ChangeReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.KpiChangeReasonRequired, $"Give the reason for the change ({ChangeReasonMin} to {ReasonMax} characters).",
                Errors("changeReason", $"Enter {ChangeReasonMin} to {ReasonMax} characters."));
        var citation = Clean(body.Citation);
        if (citation is { Length: > CitationMax }) throw new ValidationException("citation", $"Keep the citation to {CitationMax} characters.");
        var inForce = KpiStore.InForce(vs, today);
        if (inForce is not null && store.StoredParameters(formula, inForce).Canonical == p.Canonical)
            throw new CodedException(422, ReportingErrors.KpiNoChange, "These are the parameters already in force; nothing would change.");

        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var row = new KpiDefinitionVersion
        {
            OrgId = orgId, Id = Ids.New(), KpiDefinitionId = d.Id, VersionNo = vs.Max(v => v.VersionNo) + 1, Status = Run6ReportingValues.VersionDraft, Parameters = p.Canonical,
            FormulaText = text.FormulaText, InclusionRules = text.InclusionRules, TimeBasis = text.TimeBasis, EffectiveFrom = from, ChangeReason = reason, Citation = citation,
            CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new CodedException(409, ReportingErrors.KpiDraftExists, "Someone drafted a version of this KPI at the same moment. Reload and try again.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionDrafted, ReportingEntityTypes.KpiDefinitionVersion, row.Id, null,
            new { code = d.Code, version_no = row.VersionNo, parameters = p.ToJson(), effective_from = row.EffectiveFrom, kind = "created" }, reason), ct);
        await NotifyApproversAsync(d, row, ct);
        log.LogInformation("KPI {Code} version {VersionNo} drafted", d.Code, row.VersionNo);
        return (await VersionViewsAsync([row], hide, ct))[0];
    }

    public async Task<KpiVersionView> ApproveAsync(string code, int versionNo, KpiApproveBody body, CancellationToken ct)
    {
        var (d, formula) = await store.DefinitionAsync(code, ct);
        var vs = await store.VersionsAsync(d.Id, ct, track: true);
        var v = vs.FirstOrDefault(x => x.VersionNo == versionNo) ?? throw new NotFoundException("KPI version");
        if (v.Status != Run6ReportingValues.VersionDraft) throw new CodedException(409, ReportingErrors.KpiVersionNotDraft, "Only a draft version can be approved.");
        if (v.CreatedBy == gate.ActorId) throw new CodedException(409, ReportingErrors.KpiSelfApproval, "A different person must approve this version: you drafted it.");
        if (body.RowVersion is { } rv && rv != v.RowVersion) throw new ConcurrencyException((await VersionViewsAsync([v], await HideOfAsync(formula, ct), ct))[0]);
        var openFrom = await store.LatestSiteTodayAsync(ct); // CO-R7-11 (CSE-R6-25): the latest of the organization and every site's local today
        if (v.EffectiveFrom < openFrom)
            throw new CodedException(409, ReportingErrors.KpiEffectiveDatePassed, "The effective date of this draft has passed. Withdraw it and draft again with a new date.");

        var now = clock.UtcNow;
        // K282 and the ux_kpi_version_effective index: the version being replaced is superseded FIRST, in its own statement, same unit of work
        var replaced = vs.Where(x => x.Status == Run6ReportingValues.VersionApproved).OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNo).FirstOrDefault();
        if (replaced is not null)
        {
            replaced.Status = Run6ReportingValues.VersionSuperseded;
            replaced.SupersededAt = now;
            replaced.SupersededReason = Run6ReportingValues.SupersededReplaced;
            replaced.SupersededByVersionId = v.Id;
            if (replaced.EffectiveTo is null)
            {
                var to = v.EffectiveFrom.AddDays(-1);
                var floor = replaced.EffectiveFrom.AddDays(-1);
                replaced.EffectiveTo = to < floor ? floor : to;
            }

            replaced.UpdatedBy = gate.ActorId;
            await db.SaveChangesAsync(ct);
        }

        v.Status = Run6ReportingValues.VersionApproved;
        v.ApprovedBy = gate.ActorId;
        v.ApprovedAt = now;
        v.UpdatedBy = gate.ActorId;
        await db.SaveChangesAsync(ct);

        var oldParameters = replaced is null ? null : store.StoredParameters(formula, replaced).ToJson();
        await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionApproved, ReportingEntityTypes.KpiDefinitionVersion, v.Id,
            new { code = d.Code, version_no = replaced?.VersionNo, parameters = oldParameters },
            new { code = d.Code, version_no = v.VersionNo, parameters = store.StoredParameters(formula, v).ToJson(), effective_from = v.EffectiveFrom }), ct);
        if (replaced is not null)
        {
            await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionSuperseded, ReportingEntityTypes.KpiDefinitionVersion, replaced.Id, new { status = Run6ReportingValues.VersionApproved },
                new { code = d.Code, version_no = replaced.VersionNo, kind = Run6ReportingValues.SupersededReplaced, by_version_no = v.VersionNo, effective_to = replaced.EffectiveTo }), ct);
        }

        log.LogInformation("KPI {Code} version {VersionNo} approved", d.Code, v.VersionNo);
        return (await VersionViewsAsync([v], await HideOfAsync(formula, ct), ct))[0];
    }

    public async Task<KpiVersionView> RejectAsync(string code, int versionNo, KpiReasonBody body, CancellationToken ct)
    {
        var (d, v) = await DraftRowAsync(code, versionNo, ct);
        if (v.CreatedBy == gate.ActorId) throw new CodedException(409, ReportingErrors.KpiSelfApproval, "You drafted this version; withdraw it instead, or ask another approver to reject it.");
        return await CloseDraftAsync(d, v, Run6ReportingValues.SupersededRejected, body.Reason, ct);
    }

    public async Task<KpiVersionView> WithdrawAsync(string code, int versionNo, KpiReasonBody body, CancellationToken ct)
    {
        var (d, v) = await DraftRowAsync(code, versionNo, ct);
        if (v.CreatedBy != gate.ActorId && !await gate.HasAsync(Areas.Reports, Actions.Administer, ct))
            throw new ForbiddenException("Only the drafter or a reports administrator can withdraw a draft.");
        return await CloseDraftAsync(d, v, Run6ReportingValues.SupersededDiscarded, body.Reason, ct);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private async Task<(KpiDefinition, KpiDefinitionVersion)> DraftRowAsync(string code, int versionNo, CancellationToken ct)
    {
        var (d, _) = await store.DefinitionAsync(code, ct);
        var v = await db.Set<KpiDefinitionVersion>().FirstOrDefaultAsync(x => x.KpiDefinitionId == d.Id && x.VersionNo == versionNo, ct) ?? throw new NotFoundException("KPI version");
        if (v.Status != Run6ReportingValues.VersionDraft) throw new CodedException(409, ReportingErrors.KpiVersionNotDraft, "Only a draft version can be rejected or withdrawn.");
        return (d, v);
    }

    private async Task<KpiVersionView> CloseDraftAsync(KpiDefinition d, KpiDefinitionVersion v, string kind, string? rawReason, CancellationToken ct)
    {
        var reason = Clean(rawReason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give a reason of {ReasonMin} to {ReasonMax} characters.", Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
        v.Status = Run6ReportingValues.VersionSuperseded;
        v.SupersededAt = clock.UtcNow;
        v.SupersededReason = kind;
        v.SupersededNote = reason;
        v.UpdatedBy = gate.ActorId;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionSuperseded, ReportingEntityTypes.KpiDefinitionVersion, v.Id, new { status = Run6ReportingValues.VersionDraft },
            new { code = d.Code, version_no = v.VersionNo, kind, reason }, reason), ct);
        var formula = KpiComputeRegistry.Find(d.ComputeKey);
        return (await VersionViewsAsync([v], formula is null ? null : await HideOfAsync(formula, ct), ct))[0];
    }

    /// <summary>The version views; <paramref name="hideCostOf"/> (the formula, when the caller lacks the cost right) drops cost parameters and rebuilds the text (the stored text is unchanged).</summary>
    private async Task<List<KpiVersionView>> VersionViewsAsync(IReadOnlyList<KpiDefinitionVersion> vs, KpiFormula? hideCostOf, CancellationToken ct)
    {
        var names = await store.NamesAsync(vs.Select(v => (Guid?)v.CreatedBy).Concat(vs.Select(v => v.ApprovedBy)), ct);
        var canApprove = await gate.HasAsync(Areas.Reports, Actions.Approve, ct);
        var canAdminister = await gate.HasAsync(Areas.Reports, Actions.Administer, ct);
        var me = gate.ActorId;
        return
        [
            .. vs.OrderByDescending(v => v.VersionNo).Select(v =>
            {
                var actions = new List<string>();
                string? disabled = null;
                if (v.Status == Run6ReportingValues.VersionDraft)
                {
                    var mine = v.CreatedBy == me;
                    if (canApprove && !mine) actions.AddRange([Approve, Reject]);
                    if (mine || canAdminister) actions.Add(Withdraw);
                    if (mine) disabled = YouDrafted;
                }

                return new KpiVersionView(v.VersionNo, v.Status, Parameters(v, hideCostOf), hideCostOf is null ? v.FormulaText : HiddenText(hideCostOf, v).FormulaText, v.InclusionRules,
                    v.TimeBasis, v.EffectiveFrom, v.EffectiveTo, v.ChangeReason,
                    v.Citation, v.CreatedBy, names.GetValueOrDefault(v.CreatedBy), v.CreatedAt, v.ApprovedBy, v.ApprovedBy is { } a ? names.GetValueOrDefault(a) : null, v.ApprovedAt,
                    v.SupersededReason, v.SupersededNote, v.RowVersion, actions, disabled);
            }),
        ];
    }

    private async Task<KpiTargetSummary> TargetSummaryAsync(KpiDefinition d, KpiTarget t, CancellationToken ct)
    {
        // the status of the latest current tenant roll-up day snapshot, only when the caller may read that row (source verb on all sites, cost right)
        string? status = null;
        var formula = KpiComputeRegistry.Find(d.ComputeKey);
        if (formula is not null)
        {
            try
            {
                var scope = await gate.ScopeAsync(formula.Sources, null, ct);
                if (scope.AllSitesVisible && (!d.NeedsCost || scope.CostAllowed))
                {
                    var latest = await db.Set<KpiSnapshot>().AsNoTracking()
                        .Where(s => s.KpiDefinitionId == d.Id && s.ScopeKind == Run6ReportingValues.ScopeAll && s.PeriodKind == Run6ReportingValues.PeriodDay)
                        .Where(s => !db.Set<KpiSnapshot>().Any(n => n.SupersedesId == s.Id))
                        .OrderByDescending(s => s.PeriodStart).FirstOrDefaultAsync(ct);
                    if (latest is not null && t.EffectiveFrom <= latest.PeriodEnd && (t.EffectiveTo is null || t.EffectiveTo >= latest.PeriodEnd))
                        status = KpiRag.Status(latest.Value, t.Value, t.Direction, await rag.BandAsync(ct));
                }
            }
            catch (CodedException)
            {
                status = null; // no source verb: the target shows without a status
            }
        }

        return new KpiTargetSummary(t.Value, t.Direction, t.SiteId, status, KpiRag.Text(status));
    }

    private async Task NotifyApproversAsync(KpiDefinition d, KpiDefinitionVersion v, CancellationToken ct)
    {
        var users = await db.Set<AppUser>().AsNoTracking().Where(u => u.Status == "active" && u.Id != SystemActor.Id && u.Id != v.CreatedBy).OrderBy(u => u.Id)
            .Select(u => u.Id).ToListAsync(ct);
        var to = new List<Guid>();
        foreach (var u in users)
        {
            var a = await evaluator.ForUserAsync(u, null, ct);
            if (a.Has(Areas.Reports, Actions.Approve) && a.Has(Areas.Reports, Actions.View)) to.Add(u);
        }

        if (to.Count == 0) return;
        var drafter = (await store.NamesAsync([v.CreatedBy], ct)).GetValueOrDefault(v.CreatedBy) ?? "A reports administrator";
        var data = new Dictionary<string, string>
        {
            ["kpi"] = d.Name, ["drafter"] = drafter, ["version"] = v.VersionNo.ToString(CultureInfo.InvariantCulture),
            ["effective"] = v.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["link"] = $"/reports/kpi/{d.Code}/versions",
        };
        await notifier.NotifyAsync(new NotifyRequest(ReportingNotificationTypes.KpiDraftPending, to, data, ReportingEntityTypes.KpiDefinitionVersion, v.Id,
            $"{ReportingNotificationTypes.KpiDraftPending}:{v.Id:N}"), ct);
    }

    private KpiCurrentView? Current(KpiDefinitionVersion? v, KpiFormula? hideCostOf) =>
        v is null ? null : new KpiCurrentView(v.VersionNo, v.EffectiveFrom, hideCostOf is null ? v.FormulaText : HiddenText(hideCostOf, v).FormulaText, v.InclusionRules, v.TimeBasis,
            v.Citation);

    /// <summary>The text of a stored version rebuilt for a reader without the cost right (no cost parameter value in it).</summary>
    private KpiTextView HiddenText(KpiFormula f, KpiDefinitionVersion v) => f.Build(store.StoredParameters(f, v), new KpiTextContext(null, HideCost: true));

    private static JsonObject Parameters(KpiDefinitionVersion v, KpiFormula? hideCostOf)
    {
        var parameters = Json(v.Parameters);
        if (hideCostOf is not null)
        {
            foreach (var p in hideCostOf.Params.Where(p => p.Cost)) parameters.Remove(p.Name);
        }

        return parameters;
    }

    /// <summary>The formula when the caller must not see its cost parameters (it has one and the caller lacks the cost right), else null.</summary>
    private async Task<KpiFormula?> HideOfAsync(KpiFormula formula, CancellationToken ct) =>
        formula.Params.Any(p => p.Cost) && (await ScopeOrNullAsync(formula, ct))?.CostAllowed != true ? formula : null;

    /// <summary>
    /// K294 (conservative RS1): a caller without the cost right may not set a cost parameter: sending one is 403 report_source_forbidden; the
    /// parameter is carried over unchanged from the version in force (the caller's form never shows it).
    /// </summary>
    private async Task<(KpiFormula? Hide, JsonObject? Raw)> GuardCostAsync(KpiFormula formula, IReadOnlyList<KpiDefinitionVersion> vs, JsonObject? raw, CancellationToken ct)
    {
        var hide = await HideOfAsync(formula, ct);
        if (hide is null) return (null, raw);
        var cost = formula.Params.Where(p => p.Cost).ToList();
        if (raw is not null && cost.Any(p => raw.ContainsKey(p.Name)))
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, "Changing a cost parameter needs work_orders.view_costs at every site of this KPI's data.");
        var inForce = KpiStore.InForce(vs, await store.OrgTodayAsync(ct));
        if (inForce is null) return (hide, raw);
        var filled = raw?.DeepClone() as JsonObject ?? [];
        var stored = Json(inForce.Parameters);
        foreach (var p in cost) filled[p.Name] = stored[p.Name]?.DeepClone();
        return (hide, filled);
    }

    /// <summary>A setting version; <paramref name="hideCostOf"/> (the formula, when the caller lacks the cost right) drops its cost parameters and rebuilds the text without them.</summary>
    private KpiSettingVersionView Setting(KpiDefinitionVersion v, string? createdByName, KpiFormula? hideCostOf = null)
    {
        var text = hideCostOf is null ? v.FormulaText : HiddenText(hideCostOf, v).FormulaText;
        return new KpiSettingVersionView(v.VersionNo, Parameters(v, hideCostOf), v.EffectiveFrom, text, v.Status == Run6ReportingValues.VersionDraft ? v.CreatedBy : null, createdByName,
            v.Status == Run6ReportingValues.VersionDraft ? v.CreatedAt : null);
    }

    /// <summary>The form schema of a KPI's parameters with the in-force values as defaults; a cost parameter's value is withheld without the cost right.</summary>
    private static IReadOnlyList<KpiParamSchemaView> Schema(KpiFormula? formula, KpiBounds bounds, KpiDefinitionVersion? inForce, bool costAllowed)
    {
        if (formula is null) return [];
        var current = inForce is null ? null : Json(inForce.Parameters);
        return [.. formula.Params.Select(p => p.Schema(bounds, p.Cost && !costAllowed ? null : current?[p.Name]))];
    }

    /// <summary>The caller's scope of a KPI's sources, or null when the caller holds a source verb at no site (no figure, no cost).</summary>
    private async Task<DatasetScope?> ScopeOrNullAsync(KpiFormula formula, CancellationToken ct)
    {
        try
        {
            return await gate.ScopeAsync(formula.Sources, null, ct);
        }
        catch (DomainException)
        {
            return null;
        }
    }

    internal static JsonObject Json(string text) => JsonNode.Parse(text) as JsonObject ?? [];

    internal static Dictionary<string, object?> Errors(string field, string message) => new() { ["errors"] = new Dictionary<string, string[]> { [field] = [message] } };

    internal static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
