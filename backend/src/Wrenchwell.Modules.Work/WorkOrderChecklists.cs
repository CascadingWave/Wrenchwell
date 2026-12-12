using Microsoft.EntityFrameworkCore;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>A checklist version copied onto a new order (spec 5 copy at creation).</summary>
internal sealed record ChecklistCopy(Guid TemplateId, Guid VersionId);

/// <summary>Run 9 R6 (PEN-43): a template attached because an asset of the order carries a pack flag (audited workorders.checklist.attached_by_flag).</summary>
internal sealed record FlagAttachment(Guid TemplateId, Guid VersionId, Guid FlagDefinitionId, string FlagCode, string PackCode, Guid AssetId);

/// <summary>What the creation routine copies: the resolved checklist versions and the work order template started from (F60); R6: the flag attachments.</summary>
internal sealed record ChecklistPlan(IReadOnlyList<ChecklistCopy> Copies, WorkOrderTemplate? Template, IReadOnlyList<FlagAttachment>? ByFlag = null);

/// <summary>The organization's checklist templates as resolution candidates (spec 6), with their names.</summary>
internal sealed record ChecklistCatalogEntry(CandidateTemplate Candidate, string Name, string Kind, int? VersionNo);

public sealed partial class WorkOrderService
{
    /// <summary>The candidates of spec 6: every template with its published version, withdrawn flag and active attachment rules.</summary>
    internal async Task<List<ChecklistCatalogEntry>> ChecklistCatalogAsync(CancellationToken ct)
    {
        var templates = await db.Set<ChecklistTemplate>().AsNoTracking().ToListAsync(ct);
        var rules = await db.Set<ChecklistTemplateAttachment>().AsNoTracking().Where(a => a.Active).ToListAsync(ct);
        var currentIds = templates.Where(t => t.CurrentVersionId != null).Select(t => t.CurrentVersionId!.Value).ToList();
        var numbers = await db.Set<ChecklistTemplateVersion>().AsNoTracking().Where(v => currentIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.VersionNo, ct);
        return [.. templates.Select(t => new ChecklistCatalogEntry(
            new CandidateTemplate(t.Id, t.CurrentVersionId, t.Status != ChecklistValues.Active,
                [.. rules.Where(r => r.TemplateId == t.Id).Select(r => new AttachmentRule(r.TargetKind, r.TypeValueId ?? r.AssetClassId ?? r.AssetId ?? r.PackFlagDefinitionId ?? Guid.Empty, r.AutoAttach))]),
            t.Name, t.Kind, t.CurrentVersionId is { } c ? numbers.GetValueOrDefault(c) : null))];
    }

    /// <summary>
    /// Spec 6 resolution at creation (before the number is taken, so a refusal consumes nothing): the work order template
    /// (F60; retired or unknown answers a field error on workOrderTemplateId), the explicit choice (unknown, withdrawn or never
    /// published answers a field error on checklistTemplateIds) and every auto-attach rule matching the type, an asset or an
    /// asset's class. Non-auto candidates are never attached silently.
    /// </summary>
    internal async Task<ChecklistPlan> PlanChecklistsAsync(CreateWorkOrder req, Guid typeId, IReadOnlyList<Asset> assets, CancellationToken ct, Guid? siteId = null)
    {
        WorkOrderTemplate? template = null;
        if (req.WorkOrderTemplateId is { } templateId)
        {
            template = await db.Set<WorkOrderTemplate>().AsNoTracking().SingleOrDefaultAsync(t => t.Id == templateId, ct);
            if (template is not { Status: ChecklistValues.Active }) throw new ValidationException("workOrderTemplateId", "Choose an active work order template.");
        }

        var catalog = await ChecklistCatalogAsync(ct);
        var explicitIds = (req.ChecklistTemplateIds ?? []).Distinct().ToList();
        foreach (var id in explicitIds)
        {
            var hit = catalog.FirstOrDefault(c => c.Candidate.TemplateId == id) ?? throw new ValidationException("checklistTemplateIds", "A chosen checklist was not found.");
            if (ChecklistResolver.ExplicitRefusal(hit.Candidate) is { } code)
            {
                throw new ValidationException("checklistTemplateIds", code == ChecklistCodes.TemplateWithdrawn
                    ? $"The checklist \"{hit.Name}\" is withdrawn and is not used for new work orders."
                    : $"The checklist \"{hit.Name}\" has no published version yet.");
            }
        }

        if (template?.ChecklistTemplateId is { } fromTemplate && !explicitIds.Contains(fromTemplate))
        {
            var hit = catalog.FirstOrDefault(c => c.Candidate.TemplateId == fromTemplate);
            if (hit is null || ChecklistResolver.ExplicitRefusal(hit.Candidate) is not null)
            {
                throw new ValidationException("workOrderTemplateId", "The checklist of this work order template is withdrawn or not published.");
            }

            explicitIds.Insert(0, fromTemplate);
        }

        var resolution = ChecklistResolver.Resolve(explicitIds, [.. catalog.Select(c => c.Candidate)], typeId, [.. assets.Select(a => new AssetRef(a.Id, a.AssetClassId))]);
        var copies = resolution.Attached.Select(id => catalog.Single(c => c.Candidate.TemplateId == id))
            .Select(c => new ChecklistCopy(c.Candidate.TemplateId, c.Candidate.PublishedVersionId!.Value)).ToList();
        var byFlag = siteId is { } site ? await FlagAttachmentsAsync(catalog, copies, assets, site, ct) : [];
        copies.AddRange(byFlag.Select(f => new ChecklistCopy(f.TemplateId, f.VersionId)));
        return new ChecklistPlan(copies, template, byFlag);
    }

    /// <summary>
    /// Run 9 R6 (PEN-43-AC1, AC3, AC4): after the type, asset and class rules (a fixed order: a template one of them attached is never attached
    /// again, so it writes no flag event), each live template with an auto-attach pack_flag rule whose flag is set (not cleared) on an asset of
    /// the order is attached once, when the flag's pack is on at the order's site (a site override wins over the organization switch).
    /// </summary>
    private async Task<List<FlagAttachment>> FlagAttachmentsAsync(List<ChecklistCatalogEntry> catalog, List<ChecklistCopy> copies, IReadOnlyList<Asset> assets, Guid site,
        CancellationToken ct)
    {
        var result = new List<FlagAttachment>();
        if (assets.Count == 0) return result;
        var attached = copies.Select(c => c.TemplateId).ToHashSet();
        var candidates = catalog.Where(c => !c.Candidate.Withdrawn && c.Candidate.PublishedVersionId is not null && !attached.Contains(c.Candidate.TemplateId)
                                            && c.Candidate.Rules.Any(r => r.AutoAttach && r.TargetKind == ChecklistTargetKinds.PackFlag)).ToList();
        if (candidates.Count == 0) return result;
        var definitionIds = candidates.SelectMany(c => c.Candidate.Rules.Where(r => r.AutoAttach && r.TargetKind == ChecklistTargetKinds.PackFlag).Select(r => r.TargetId)).Distinct().ToList();
        var assetIds = assets.Select(a => a.Id).ToList();
        var flags = await db.Set<AssetPackFlag>().AsNoTracking().Where(f => assetIds.Contains(f.AssetId) && f.ClearedAt == null && definitionIds.Contains(f.PackFlagDefinitionId))
            .Select(f => new { f.AssetId, f.PackFlagDefinitionId }).ToListAsync(ct);
        if (flags.Count == 0) return result;
        var definitions = await (from d in db.Set<PackFlagDefinition>().AsNoTracking()
                                 join pk in db.Set<Pack>().AsNoTracking() on d.PackId equals pk.Id
                                 where definitionIds.Contains(d.Id)
                                 select new { d.Id, d.Code, Pack = pk.Code }).ToListAsync(ct);
        var on = await packs.ActiveAsync([.. definitions.Select(d => d.Pack).Distinct()], site, ct);
        foreach (var c in candidates)
        {
            foreach (var rule in c.Candidate.Rules.Where(r => r.AutoAttach && r.TargetKind == ChecklistTargetKinds.PackFlag))
            {
                var def = definitions.FirstOrDefault(d => d.Id == rule.TargetId);
                if (def is null || !on.Contains(def.Pack)) continue;
                var hit = assetIds.FirstOrDefault(a => flags.Any(f => f.AssetId == a && f.PackFlagDefinitionId == def.Id));
                if (hit == Guid.Empty) continue;
                result.Add(new FlagAttachment(c.Candidate.TemplateId, c.Candidate.PublishedVersionId!.Value, def.Id, def.Code, def.Pack, hit));
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// Run 9 R6 (PEN-44): the stored limits of a number step's limit key, snapshotted at creation (a later change never moves an open order):
    /// the live set of the asset's class (the step's asset line, or the first asset of the order with one), otherwise a live set of a pack that is
    /// on at the site; only a set in force on the site's date and in the step's unit (or with no unit) counts. Null when nothing applies.
    /// </summary>
    private async Task<Func<string, Guid?, Guid?, (decimal? Min, decimal? Max, Guid? UnitId)?>> LimitResolverAsync(WorkOrder w, IReadOnlyList<ChecklistTemplateStep> steps, CancellationToken ct)
    {
        var keys = steps.Where(s => s.StepType == ChecklistStepTypes.Number && s.LimitKey != null && s.MinValue == null && s.MaxValue == null).Select(s => s.LimitKey!).Distinct().ToList();
        if (keys.Count == 0) return (_, _, _) => null;
        var today = await R5Reads.LocalDateAsync(db, w.SiteId, clock.UtcNow, ct);
        var sets = await db.Set<ChecklistLimitSet>().AsNoTracking().Where(l => keys.Contains(l.LimitKey) && l.RetiredAt == null && l.EffectiveFrom <= today).ToListAsync(ct);
        if (sets.Count == 0) return (_, _, _) => null;
        var lines = await (from l in db.Set<WorkOrderAsset>().AsNoTracking()
                           join a in db.Set<Asset>().AsNoTracking() on l.AssetId equals a.Id
                           where l.WorkOrderId == w.Id
                           orderby l.Sequence
                           select new { l.Id, a.AssetClassId }).ToListAsync(ct);
        var packCodes = sets.Where(l => l.SourceKind == R6Values.LimitSourcePack).Select(l => l.PackCode!).Distinct().ToList();
        var on = packCodes.Count == 0 ? new HashSet<string>() : (await packs.ActiveAsync(packCodes, w.SiteId, ct)).ToHashSet();
        return (key, line, unit) =>
        {
            bool Fits(ChecklistLimitSet l) => l.LimitKey == key && (l.UnitValueId is null || l.UnitValueId == unit);
            var classes = line is { } li ? lines.Where(x => x.Id == li).Select(x => x.AssetClassId).ToList() : lines.Select(x => x.AssetClassId).ToList();
            foreach (var cls in classes)
            {
                if (sets.FirstOrDefault(l => l.SourceKind == R6Values.LimitSourceClass && l.AssetClassId == cls && Fits(l)) is { } byClass) return (byClass.MinValue, byClass.MaxValue, byClass.UnitValueId);
            }

            var byPack = sets.Where(l => l.SourceKind == R6Values.LimitSourcePack && on.Contains(l.PackCode!) && Fits(l)).OrderBy(l => l.PackCode, StringComparer.Ordinal).FirstOrDefault();
            return byPack is null ? null : (byPack.MinValue, byPack.MaxValue, byPack.UnitValueId);
        };
    }

    /// <summary>
    /// Spec 5 copy at creation (D7): each resolved published version is copied into work_order_step rows (once for the order,
    /// or once per asset line when repeat_per_asset), each a full snapshot with its source version and step, and its safety
    /// items into work_order_safety_item (definitions only; acknowledgement is R4b). A later template edit never changes them.
    /// </summary>
    /// <remarks>Run 4 R5 (K82): <paramref name="onLine"/> puts every step of the copies on that one asset line (a route stop's checklist);
    /// step and safety item sequences continue after the order's existing ones (several copies on one order).</remarks>
    internal async Task CopyChecklistsAsync(WorkOrder w, IReadOnlyList<ChecklistCopy> copies, IReadOnlyList<Guid> lineIds, CancellationToken ct, Guid? onLine = null)
    {
        if (copies.Count == 0) return;
        var versionIds = copies.Select(c => c.VersionId).ToList();
        var steps = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => versionIds.Contains(s.VersionId) && s.RemovedAt == null).ToListAsync(ct);
        var items = await db.Set<ChecklistTemplateSafetyItem>().AsNoTracking().Where(s => versionIds.Contains(s.VersionId) && s.RemovedAt == null).ToListAsync(ct);
        var unitIds = steps.Where(s => s.UnitId != null).Select(s => s.UnitId!.Value).Distinct().ToList();
        var units = await db.Set<ConfigListValue>().AsNoTracking().Where(v => unitIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Label, ct);
        var permitIds = items.Where(i => i.PermitTemplateId != null).Select(i => i.PermitTemplateId!.Value).Distinct().ToList();
        var permits = await db.Set<PermitTemplate>().AsNoTracking().Where(p => permitIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.LegallyRequired, ct);

        var limits = await LimitResolverAsync(w, steps, ct); // Run 9 R6 (PEN-44)
        // Run 13b R3 (HR20, F1553): a limit-key step with no unit takes the unit of the licensee's limit set (its label too)
        var setUnits = await db.Set<ChecklistLimitSet>().AsNoTracking().Where(l => l.UnitValueId != null && l.RetiredAt == null).Select(l => l.UnitValueId!.Value).Distinct().ToListAsync(ct);
        foreach (var v in await db.Set<ConfigListValue>().AsNoTracking().Where(v => setUnits.Contains(v.Id) && !unitIds.Contains(v.Id)).ToListAsync(ct)) units[v.Id] = v.Label;
        var sequence = await db.Set<WorkOrderStep>().Where(s => s.WorkOrderId == w.Id).MaxAsync(s => (int?)s.Sequence, ct) ?? 0;
        var safetySequence = await db.Set<WorkOrderSafetyItem>().Where(s => s.WorkOrderId == w.Id).MaxAsync(s => (int?)s.Sequence, ct) ?? 0;
        foreach (var copy in copies)
        {
            foreach (var s in steps.Where(s => s.VersionId == copy.VersionId).OrderBy(s => s.Sequence))
            {
                foreach (var line in onLine is { } stopLine ? [stopLine] : ChecklistResolver.CopyTargets(s.RepeatPerAsset, lineIds))
                {
                    var stored = s.LimitKey is { } key && s.MinValue is null && s.MaxValue is null ? limits(key, line, s.UnitId) : null;
                    db.Add(new WorkOrderStep
                    {
                        Id = Ids.New(), WorkOrderId = w.Id, WorkOrderAssetId = line, Sequence = ++sequence, SourceTemplateId = copy.TemplateId, SourceVersionId = copy.VersionId,
                        SourceStepId = s.Id, StepType = s.StepType, Label = s.Label, HelpText = s.HelpText, Required = s.Required, BeforeStart = s.BeforeStart,
                        BlockMode = s.BlockMode, UnitId = s.UnitId ?? stored?.UnitId, MinValue = stored?.Min ?? s.MinValue, MaxValue = stored?.Max ?? s.MaxValue, MeterId = s.MeterId, MaxLength = s.MaxLength,
                        MinCount = s.MinCount, AllowBeforeAfter = s.AllowBeforeAfter, MeaningId = s.MeaningId, SignerRoleId = s.SignerRoleId, Choices = s.Choices,
                        OnFail = s.OnFail, NotifyRoleIds = s.NotifyRoleIds, NotifyUserIds = s.NotifyUserIds, FollowUpTypeId = s.FollowUpTypeId,
                        OfferOutOfService = s.OfferOutOfService, Unit = (s.UnitId ?? stored?.UnitId) is { } u ? units.GetValueOrDefault(u) : (s.StepType == ChecklistStepTypes.Number && s.LimitKey is not null ? WorkOrderStepService.UnitNotSetPlaceholder : null), Result = StepResults.Pending, // F1558
                        LimitKey = s.LimitKey, OnOutOfRange = s.OnOutOfRange,
                        PackStepCode = s.PackStepCode, // Run 12 R6 cluster H (M128, F888): the snapshot carries the pack step's stable code
                        NotifyOnSkip = s.NotifyOnSkip, // Run 15 R5 (M272; FDA-07, FDA-11): a skip of this step raises the skip notice (snapshot, immutable)
                    });
                }
            }

            foreach (var i in items.Where(i => i.VersionId == copy.VersionId).OrderBy(i => i.Sequence))
            {
                db.Add(new WorkOrderSafetyItem
                {
                    Id = Ids.New(), WorkOrderId = w.Id, Sequence = ++safetySequence, Origin = ChecklistValues.OriginTemplate, SourceTemplateId = copy.TemplateId,
                    SourceVersionId = copy.VersionId, SourceItemId = i.Id, Kind = i.Kind, Text = i.Text, PpeValueId = i.PpeValueId, PermitTemplateId = i.PermitTemplateId,
                    LegallyRequired = i.PermitTemplateId is { } p ? permits.GetValueOrDefault(p) : null, DocumentRevisionId = i.DocumentRevisionId, Required = i.Required,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// C10 / F58: completion (WO12) is refused while a required step has no result, naming the steps; inspection_incomplete
    /// when one of them belongs to a template that produces an inspection record.
    /// </summary>
    private async Task EnsureStepsCompleteAsync(WorkOrder w, CancellationToken ct)
    {
        var steps = await LiveStepsAsync(w.Id, ct); // R5a F72: the steps of a removed asset line no longer count
        var missing = StepResultRules.MissingForCompletion([.. steps.Select(Snapshot)]);
        if (missing.Count == 0) return;
        var templateIds = steps.Where(s => missing.Any(m => m.Id == s.Id)).Select(s => s.SourceTemplateId).Distinct().ToList();
        var inspection = await db.Set<ChecklistTemplate>().AnyAsync(t => templateIds.Contains(t.Id) && t.ProducesInspectionRecord, ct);
        var labels = missing.Select(m => m.Label).Distinct().ToList();
        throw new CodedException(StepConflict, inspection ? ChecklistCodes.InspectionIncomplete : ChecklistCodes.ChecklistIncomplete,
            "Record these steps before completing: " + string.Join(", ", labels) + ".",
            new Dictionary<string, object?> { ["missing"] = missing.Select(m => new { id = m.Id, label = m.Label, workOrderAssetId = m.WorkOrderAssetId }).ToArray() });
    }

    private const int StepConflict = 409;

    internal static StepSnapshot Snapshot(WorkOrderStep s) =>
        new(s.Id, s.WorkOrderAssetId, s.StepType, s.Label, s.Required, s.Result, s.MinValue, s.MaxValue, s.MaxLength, s.MinCount, ChecklistTemplateService.Choices(s.Choices));

    /// <summary>R5a (F72): the order's steps, without the steps of a removed asset line (order-level steps always count); Run 4 R5 (K82): nor of a skipped route stop.</summary>
    private async Task<List<WorkOrderStep>> LiveStepsAsync(Guid workOrderId, CancellationToken ct) =>
        await (from s in db.Set<WorkOrderStep>().AsNoTracking()
               where s.WorkOrderId == workOrderId
                     && (s.WorkOrderAssetId == null || db.Set<WorkOrderAsset>().Any(l => l.Id == s.WorkOrderAssetId && l.RemovedAt == null && l.SkipReason == null)) // Run 4 R5 (K82): nor of a skipped stop
               orderby s.Sequence
               select s).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ for the step service

    /// <summary>The order if the caller may see it (404 otherwise, F15).</summary>
    internal Task<WorkOrder> VisibleOrderAsync(Guid id, CancellationToken ct, bool track = false) => VisibleAsync(id, ct, track);

    /// <summary>
    /// Run 8 R5b: <see cref="VisibleOrderAsync"/> for a page of orders in ONE read - the orders of the tenant scope the caller may
    /// see (work_orders.view at the order's site, checked once per distinct site); an invisible or unknown id is simply absent.
    /// </summary>
    internal async Task<List<WorkOrder>> VisibleOrdersAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var rows = await db.Set<WorkOrder>().AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(ct);
        var seen = new Dictionary<Guid, bool>();
        foreach (var site in rows.Select(r => r.SiteId).Distinct())
        {
            seen[site] = await access.HasForSiteAsync(Areas.WorkOrders, Actions.View, site, ct);
        }

        return [.. rows.Where(r => seen[r.SiteId])];
    }

    /// <summary>Run 9 R4 (PEN-30-AC5): the order's id when the caller may see it; the unknown-id 404 otherwise (another organization, another site).</summary>
    public async Task<Guid> EnsureVisibleAsync(Guid id, CancellationToken ct = default) => (await VisibleAsync(id, ct)).Id;

    internal Task<WorkOrderView> ViewOfAsync(WorkOrder w, CancellationToken ct) => ViewAsync(w, ct);

    /// <summary>A step's occurred-at under the order's late-entry rule (spec 2.4; rule data workorders.timestamps).</summary>
    internal async Task<(DateTimeOffset Occurred, bool Late, string? LateReason)> StepTimingAsync(DateTimeOffset? occurredAt, string? lateReason, CancellationToken ct)
    {
        var t = await TimingAsync(occurredAt, Clean(lateReason), clock.UtcNow, ct);
        return (t.Occurred, t.Late, t.LateReason);
    }
}
