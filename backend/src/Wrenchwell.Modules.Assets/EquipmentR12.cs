using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// Run 12 R4 (S19, F552): the asset_classes handler. The items are content data of the pack version (code, name, citation and the optional
/// links of a class: idle_rule_set, return_confirmation_template, identifier_required, and from R4c portable); the organization's classes are materialized when the
/// pack is switched on (<see cref="PackAssetClassProvisioner"/>), never at load time.
/// </summary>
public sealed class AssetClassesPackHandler : IPackContentHandler
{
    public string Key => "asset_classes";

    public int Order => 22;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of asset classes");
            yield break;
        }

        // Run 13b R1 (HR3, HCF-11): the optional parent key names another class code of the same file; no class is its own ancestor
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray())
        {
            if (PackItemText.Str(item, "code") is not { } c) continue;
            codes.Add(c);
            if (PackItemText.Str(item, "parent") is { } p) parents[c] = p;
        }

        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("parent", out var pv))
            {
                var own = PackItemText.Str(item, "code");
                if (pv.ValueKind != JsonValueKind.String || !codes.Contains(pv.GetString()!)) yield return new PackProblem(fileName, at + ".parent", "must name another asset class code of this file");
                else if (own is not null && ParentCycle(own, parents)) yield return new PackProblem(fileName, at + ".parent", "makes the class its own ancestor (a cycle)");
            }

            if (PackItemText.Str(item, "code") is not { Length: >= 2 and <= 120 }) yield return new PackProblem(fileName, at + ".code", "is required");
            if (PackItemText.Str(item, "name") is not { Length: >= 2 and <= 200 }) yield return new PackProblem(fileName, at + ".name", "is required (2 to 200 characters)");
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("portable", out var portable) && portable.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                yield return new PackProblem(fileName, at + ".portable", "is true or false");
            // Run 13 R1 (FL2, FL3, FL5; spec R1 2.2): the class rules the pack ships, validated at load (unknown keys refused with file and path)
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("pack_config", out var config))
                foreach (var (p, m) in ClassPackConfigRules.Validate(config)) yield return new PackProblem(fileName, at + ".pack_config" + p, m);
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;

    private static bool ParentCycle(string start, IReadOnlyDictionary<string, string> parents)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { start };
        var at = start;
        while (parents.TryGetValue(at, out var up))
        {
            if (!seen.Add(up)) return true;
            at = up;
        }

        return false;
    }
}

/// <summary>Small readers of pack item JSON (shared by the R4 handlers of this module).</summary>
internal static class PackItemText
{
    public static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>
/// Run 12 R4 (S19; spec 2): at switch-on each asset class of the pack's latest content becomes one organization class (found by name, else
/// created active; audited asset_class.created with the pack as source). Idempotent: an existing class of the same name is kept as it is.
/// </summary>
public sealed class PackAssetClassProvisioner(AppDbContext db, IAuditWriter audit) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId) // Run 12 Gate 4 (CSE-17): the version pinned at the switch-on
            .Select(v => v.Content).FirstOrDefaultAsync(ct);
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest["asset_classes"] is not JsonArray items) return;
        var starterLabel = (string?)manifest["starterLabel"] ?? PackStarter.Label; // Run 13 R1 (FL14): the pack's own starter label
        foreach (var item in items.OfType<JsonObject>())
        {
            var name = ((string?)item["name"])?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            var code = (string?)item["code"];
            var packConfig = item["pack_config"] is JsonObject pc ? pc.ToJsonString() : null;
            // review fix cluster E (fixitems_r4 6, M127): the class carrying the item's code is the pack class whatever its name now is
            if (code is not null && await db.Set<AssetClass>().SingleOrDefaultAsync(c => c.PackItemCode == code, ct) is { } coded)
            {
                // Run 14 R1 (F8, M224): the class carries the pack that provisioned it (back-filled once, idempotent)
                if (coded.PackId is null)
                {
                    coded.PackId = packId;
                    await db.SaveChangesAsync(ct);
                }

                // Run 13 R1 (F1207): a newer pinned content version applies its class rules to the class it provisioned (audited); same rules: no change
                if (packConfig is not null && !SameJson(coded.PackConfig, packConfig))
                {
                    var old = coded.PackConfig;
                    coded.PackConfig = packConfig;
                    await db.SaveChangesAsync(ct);
                    await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.PackConfigUpdated, "asset_class", coded.Id, new { pack_config = old },
                        new { pack = packCode, code, pack_config = packConfig }, null, SiteId: siteId), ct);
                }

                continue;
            }
            var normalized = name.ToLowerInvariant();
            // an existing class of that name is kept as it is; Run 13b R1 (F1525, HCF-11-AC4): reported once per class by an audit row
            if (await db.Set<AssetClass>().AsNoTracking().FirstOrDefaultAsync(c => c.NameNormalized == normalized, ct) is { } kept)
            {
                if (!await db.Set<AuditEvent>().AsNoTracking().AnyAsync(e => e.Action == AssetPackClassEvents.KeptExisting && e.EntityId == kept.Id, ct))
                    await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.KeptExisting, "asset_class", kept.Id, null,
                        new { pack = packCode, code, class_id = kept.Id, name = kept.Name }, null, SiteId: siteId), ct);
                continue;
            }
            // Run 12 R4c (O-3): the item's portable key (custody check-out needs a portable class); absent = not portable
            var cls = new AssetClass
            {
                Id = Ids.New(), Name = name, Status = "active", Description = starterLabel, IsPortable = (bool?)item["portable"] ?? false, PackItemCode = code,
                PackConfig = packConfig, PackId = packId, // Run 14 R1 (F8, M224)
            };
            db.Add(cls);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("asset_class.created", "asset_class", cls.Id, null,
                new { name = cls.Name, source = "pack", pack = packCode, code = (string?)item["code"], citation = (string?)item["citation"], is_portable = cls.IsPortable }, null, SiteId: siteId), ct);
            if (packConfig is not null)
                await audit.WriteAsync(new AuditEntry(AssetPackClassEvents.PackProvisioned, "asset_class", cls.Id, null,
                    new { pack = packCode, code, pack_config = packConfig }, null, SiteId: siteId), ct);
        }

        // Run 13b R1 (HR3, HCF-11-AC1): a pack class whose item names a parent class of the same file gets that class as its parent (both
        // provisioned by the pack; a kept tenant class is never re-parented); idempotent (set once, never moved)
        foreach (var item in items.OfType<JsonObject>())
        {
            if ((string?)item["code"] is not { } childCode || (string?)item["parent"] is not { } parentCode) continue;
            var child = await db.Set<AssetClass>().SingleOrDefaultAsync(c => c.PackItemCode == childCode && c.PackId == packId, ct);
            var parent = await db.Set<AssetClass>().AsNoTracking().SingleOrDefaultAsync(c => c.PackItemCode == parentCode && c.PackId == packId, ct);
            if (child is null || parent is null || child.ParentClassId is not null) continue;
            child.ParentClassId = parent.Id;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Run 14 R1 (RR4, F6): an adopted newer content version (now pinned) re-applies the class rules and sets pack_id, as at a switch-on.</summary>
    public Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        OnSwitchedOnAsync(packId, packCode, siteId, at, ct);

    private static bool SameJson(string? a, string? b) =>
        a is not null && b is not null && JsonNode.DeepEquals(JsonNode.Parse(a), JsonNode.Parse(b));
}

/// <summary>The HTTP status of the gate's refusals (kept outside the [RuleGoverned] types: a protocol number, not a rule value).</summary>
internal static class EquipmentHttp
{
    public const int Conflict = 409;
}

/// <summary>The starter marking of materialized pack content (F552).</summary>
public static class PackStarter
{
    public const string Label = PackManifestValidator.StarterLabel;
}

/// <summary>
/// F528 (S19, spec 3): the internal out-of-service path of a failed check. No work order right is asked (the check already authorized the
/// person); person only (S27); the asset row is locked first so a check and a return never interleave (SAF-58-AC5); an asset already out of
/// service gets no second episode. Writes the status event (source preuse, inspection or step_limit; the defect or follow-up order; the reason;
/// created by the person) and assets.outofservice.set_by_check in the caller's transaction.
/// </summary>
[RuleGoverned]
public sealed class OutOfServiceService(AppDbContext db, IAuditWriter audit, IRefusalAudit refusals, IActorContext actor, IClock clock, IAssetStructureReader structure)
    : IOutOfServiceService
{
    private static readonly string[] Sources = [OutOfServiceSources.PreUse, OutOfServiceSources.Inspection, OutOfServiceSources.StepLimit,
        OutOfServiceSources.Calibration]; // Run 15 R6 (FDA-28, M277): the approval of an out-of-tolerance calibration record

    public async Task<OutOfServiceByCheckResult> SetByCheckAsync(OutOfServiceByCheck request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Sources.Contains(request.Source, StringComparer.Ordinal)) throw new ArgumentOutOfRangeException(nameof(request), "Unknown out-of-service source.");
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(RegulatedActorGuard.RefusedEvent, AssetService.RecordType, request.AssetId, null,
                new
                {
                    actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "out_of_service_by_check", subject_kind = AssetService.RecordType,
                    reason = "human_only", code = RegulatedActorGuard.Code,
                }), ct);
            RegulatedActorGuard.Ensure(actor.ActorKind, actor.Source);
        }

        var status = await LockStatusAsync(request.AssetId, ct) ?? throw new NotFoundException("Asset");
        if (status == AssetStatuses.OutOfService) return new OutOfServiceByCheckResult(false, null);
        if (!AssetStatuses.IsLive(status)) return new OutOfServiceByCheckResult(false, null);
        var asset = await db.Set<Asset>().SingleAsync(a => a.Id == request.AssetId, ct);
        var loc = await structure.LocationAsync(asset.LocationId, ct);
        var now = clock.UtcNow;
        var at = request.EffectiveAt is { } given && given <= now ? given : now; // Run 15 R6 (RC7): the cause's own instant (never in the future)
        var last = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == asset.Id).MaxAsync(e => (DateTimeOffset?)e.EffectiveAt, ct);
        if (last is { } l && at < l) at = l; // never before the latest status event (the asset path's rule)
        var id = Ids.New();
        db.Add(new AssetStatusEvent
        {
            OrgId = asset.OrgId, Id = id, AssetId = asset.Id, FromStatus = status, ToStatus = AssetStatuses.OutOfService, ReasonText = request.Reason, EffectiveAt = at,
            LocationIdAtTime = asset.LocationId, Source = request.Source, WorkOrderId = request.WorkOrderId, ReasonKey = request.ReasonKey, // Run 15 R6 (M277)
        });
        await db.SaveChangesAsync(ct);
        asset.Status = AssetStatuses.OutOfService;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("asset.status_changed", AssetService.RecordType, asset.Id, new { status },
            new { status = AssetStatuses.OutOfService, reason = request.Reason, effective_at = at, recorded_at = now, source = request.Source }, request.Reason,
            SiteId: loc?.SiteId, FieldName: "status"), ct);
        await audit.WriteAsync(new AuditEntry(AssetR12Events.OutOfServiceSetByCheck, AssetService.RecordType, asset.Id, null,
            new
            {
                asset_id = asset.Id, source = request.Source, work_order_id = request.WorkOrderId, item_label = request.ItemLabel, reason = request.Reason, status_event_id = id,
                from_status = status, reason_key = request.ReasonKey,
            }, request.Reason, SiteId: loc?.SiteId), ct);
        return new OutOfServiceByCheckResult(true, id);
    }

    public async Task<string?> LockStatusAsync(Guid assetId, CancellationToken ct = default) =>
        (await db.Database.SqlQuery<string>($"SELECT status AS \"Value\" FROM app.asset WHERE id = {assetId} FOR NO KEY UPDATE").ToListAsync(ct)).FirstOrDefault();

    public async Task<(string? Reason, DateTimeOffset Since)?> OpenEpisodeAsync(Guid assetId, CancellationToken ct = default)
    {
        var status = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => a.Status).SingleOrDefaultAsync(ct);
        if (status != AssetStatuses.OutOfService) return null;
        var events = await db.Set<AssetStatusEvent>().AsNoTracking().Where(e => e.AssetId == assetId)
            .OrderByDescending(e => e.EffectiveAt).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id).ToListAsync(ct);
        var start = events.FirstOrDefault(e => e.ToStatus == AssetStatuses.OutOfService && e.FromStatus != AssetStatuses.OutOfService)
                    ?? events.FirstOrDefault(e => e.ToStatus == AssetStatuses.OutOfService);
        if (start is null) return null;
        var latest = events.First(e => e.ToStatus == AssetStatuses.OutOfService);
        var label = latest.ReasonValueId is { } v ? await db.Set<ConfigListValue>().AsNoTracking().Where(x => x.Id == v).Select(x => x.Label).SingleOrDefaultAsync(ct) : null;
        var reason = label is null ? latest.ReasonText : latest.ReasonText is null ? label : $"{label}: {latest.ReasonText}";
        return (reason, start.EffectiveAt);
    }
}

/// <summary>
/// S38 / F529 (spec 4): the generic return-to-service gate. Its data: the asset class item of the switched-on pack content (idle_rule_set,
/// return_confirmation_template), the idle rule set (bands and the refusal text, as-of today), the asset's tier inspections and the requirement
/// rows with enforcement block at signing on the class or the asset's flags. No regulatory number, class, template or flag literal here.
/// </summary>
[RuleGoverned]
public sealed class ReturnToServiceGate(AppDbContext db, IAuditWriter audit, IRefusalAudit refusals, IClock clock, RuleLookup rules, IAssetStructureReader structure,
    AssetAccess access, Wrenchwell.Modules.Scheduling.Contracts.IOverdueRegulatedReader overdue, Wrenchwell.Modules.Notifications.Contracts.IAudienceNotifier audience,
    IOpenOrderRecords orders, Wrenchwell.Modules.Inventory.Contracts.IInstrumentCalibration calibration,
    IEnumerable<Wrenchwell.Modules.Inventory.Contracts.IReturnCalibrationRule> calibrationRules)
    : IReturnToServiceGate
{
    /// <summary>Run 13 R4 (FLT-48-AC2): 409 official_order_open while an order record of a return-blocking type is open on the asset (no override).</summary>
    public Task EnsureNoOpenOrderAsync(Guid assetId, Guid? siteId, CancellationToken ct = default) =>
        OfficialOrderReturn.EnsureNoOpenOrderAsync(db, refusals, orders, assetId, siteId, ct);

    /// <summary>
    /// Run 15 R6 (FDA-28; spec Pack D R6 4.10; F1616): the calibration return gate, asked after the open-order stop on every return path. Only a
    /// measuring instrument whose profile (at its site) says return_requires_pass is decided; each registered rule is asked in turn and the first
    /// refusal answers 409 return_requires_calibration with one assets.returntoservice.refused row in its own unit (no override). Reads only.
    /// </summary>
    public async Task EnsureCalibrationPassedAsync(Guid assetId, Guid? siteId, CancellationToken ct = default)
    {
        var facts = await calibration.ReturnFactsAsync(assetId, ct);
        if (!facts.IsInstrument || !facts.ProfileRequiresPass) return;
        foreach (var rule in calibrationRules)
        {
            if (await rule.RefusalAsync(facts, ct) is not { } words) continue;
            // Run 15 G4 (CSE-7): the refusal of this regulated hard stop is never answered without its row (required write; it runs before any
            // write of the return path, so its own unit never waits on the audit chain head)
            await refusals.WriteRequiredAsync(new AuditEntry(AssetR12Events.ReturnToServiceRefused, AssetService.RecordType, assetId, null,
                new
                {
                    asset_id = assetId, path = "calibration", code = Wrenchwell.Modules.Inventory.Contracts.CalibrationR6Codes.ReturnRequiresCalibration, reason = words,
                    latest_record_id = facts.LatestApproved?.RecordId, latest_result = facts.LatestApproved?.Result, episode_reason_key = facts.EpisodeReasonKey,
                }, null, SiteId: siteId), ct);
            throw new CodedException(EquipmentHttp.Conflict, Wrenchwell.Modules.Inventory.Contracts.CalibrationR6Codes.ReturnRequiresCalibration, words,
                new Dictionary<string, object?> { ["latestRecordId"] = facts.LatestApproved?.RecordId, ["latestResult"] = facts.LatestApproved?.Result });
        }
    }

    private const string ReturnConfirmationKey = "return_confirmation_template";
    private const string InspectionSealed = "sealed"; // InspectionStates.Sealed (Scheduling.Contracts)
    private const string InspectionPass = "pass"; // InspectionValues.ResultPass
    private const string StepPassed = "passed"; // StepResults.Passed (Work.Contracts)
    private const string BandsKey = "bands";
    private const string RefusalTextKey = "refusal_text";
    private const string SubjectClass = "asset_class";
    private const string SubjectFlag = "asset_flag";
    private const string Block = "block";
    private const string Signing = "signing";

    public async Task<ReturnReadinessView> ReadinessAsync(Guid assetId, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == assetId, ct) ?? throw new NotFoundException("Asset");
        var loc = await structure.LocationAsync(asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        await access.EnsureVisibleAsync(Areas.Assets, loc.SiteId, "Asset", ct);
        var cls = await PackItems.ClassItemAsync(db, asset.AssetClassId, ct);
        // review fix cluster E (fixitems_r4 1): an out-of-service episode that began idle keeps the idle period (its tiers are asked on return)
        var idle = asset.Status is AssetStatuses.Standby or AssetStatuses.Mothballed or AssetStatuses.OutOfService ? await IdleSinceAsync(asset.Id, loc.SiteId, ct) : null;
        var today = await R5Reads.LocalDateAsync(db, loc.SiteId, clock.UtcNow, ct);
        var required = idle is { } since ? await RequiredTiersAsync(cls, since, today, ct) : [];
        var inspections = await InspectionsAsync(asset.Id, ct);
        var present = new List<ReadinessTier>();
        foreach (var tier in required)
        {
            var hit = inspections.Where(i => i.Facts.Passed && i.Facts.Sealed && i.Facts.Tier == tier && (idle is null || i.Facts.CompletedOn >= idle))
                .OrderByDescending(i => i.Facts.CompletedOn).FirstOrDefault();
            if (hit.Id != Guid.Empty) present.Add(new ReadinessTier(tier, hit.Id, hit.Facts.CompletedOn));
        }

        var missing = required.Where(t => present.All(p => p.Tier != t)).ToList();
        var order = asset.Status == AssetStatuses.OutOfService ? await OutOfServiceEpisodes.OpenOrderAsync(db, asset.Id, ct) : null;
        var confirmations = order is { } wo && wo != Guid.Empty ? await ConfirmationsAsync(cls, wo, ct, asset.Id) : null;
        var list = (confirmations ?? []).Select(c => new ReadinessConfirmation(c.Label, c.Passed)).ToList();
        var open = list.Where(c => !c.Passed).Select(c => c.Label).ToList();
        // Run 13 R3 (FL19, FLT-42 AC3, AC4; seam P9): the overdue regulated items, evaluated now (for a class whose pack data asks for them)
        var overdueItems = await ReturnSpecAsync(asset.Id, cls, ct) is not null ? await overdue.ForAssetAsync(asset.Id, ct) : null;
        return new ReturnReadinessView(asset.Id, asset.Status, idle, required, present, missing, list, open, missing.Count == 0 && open.Count == 0, overdueItems ?? []);
    }

    /// <summary>
    /// Run 13b R3 (HR17, HCF-50): the return_with_overdue block of the asset: its class's pack_config, else (a licensee class with no pack_config)
    /// the class_config_fallback of a live pack flag of the asset whose definition item carries one (data; no pack literal).
    /// </summary>
    private async Task<JsonObject?> ReturnSpecAsync(Guid assetId, JsonObject? cls, CancellationToken ct)
    {
        if (cls?["pack_config"] is JsonObject cfg) return cfg["return_with_overdue"] as JsonObject;
        return await ClassConfigFallback.ReturnBlockAsync(db, assetId, ct, clock.UtcNow); // review fix (FX3-2): the content in force at the asset's site, one shared helper
    }

    /// <summary>
    /// Run 13 R3 (FL19, FLD4; FLT-42 AC1, AC2, AC5, AC7): the return with overdue regulated items, decided before the caller writes: the class's
    /// pack_config return_with_overdue {block_flags, notice, reason_min, reason_max} (data). Blocked: one assets.returntoservice.refused row in its
    /// own unit, 409 return_blocked_overdue_regulated naming the items (no override). Reason missing: 409 overdue_regulated_reason_required.
    /// </summary>
    public async Task<OverdueReturnDecision?> DecideOverdueAsync(Guid assetId, Guid? siteId, string? reason, string path, Guid? workOrderId, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(a => a.Id == assetId, ct);
        var cls = await PackItems.ClassItemAsync(db, asset.AssetClassId, ct);
        if (await ReturnSpecAsync(assetId, cls, ct) is not { } spec) return null;
        var site = siteId ?? (await structure.LocationAsync(asset.LocationId, ct))?.SiteId;
        var items = await overdue.ForAssetAsync(assetId, ct);
        var blockFlags = (spec["block_flags"] as JsonArray ?? []).Select(f => (string?)f).OfType<string>().ToList();
        var blocking = blockFlags.Count > 0 && await (from f in db.Set<AssetPackFlag>().AsNoTracking()
                                                      join d in db.Set<PackFlagDefinition>().AsNoTracking() on f.PackFlagDefinitionId equals d.Id
                                                      where f.AssetId == assetId && f.ClearedAt == null && blockFlags.Contains(d.Code)
                                                      select f.Id).AnyAsync(ct);
        var min = (int?)spec["reason_min"] ?? 1;
        var max = (int?)spec["reason_max"] ?? int.MaxValue;
        var outcome = OverdueReturnRules.Decide(items, blocking, reason, min, max);
        var list = string.Join("; ", items.Select(i => $"{i.Name} due {i.DueLocalDate:yyyy-MM-dd}"));
        switch (outcome)
        {
            case OverdueReturnOutcome.Blocked:
                await refusals.WriteAsync(new AuditEntry(AssetR12Events.ReturnToServiceRefused, AssetService.RecordType, assetId, null,
                    new { asset_id = assetId, path, work_order_id = workOrderId, code = OverdueReturnCodes.Blocked, items = items.Select(i => new { i.Kind, i.Name, due = i.DueLocalDate, i.RefId }) },
                    null, SiteId: site), ct);
                throw new CodedException(EquipmentHttp.Conflict, OverdueReturnCodes.Blocked, "This vehicle cannot return to service while regulated items are overdue: " + list + ".",
                    new Dictionary<string, object?> { ["overdueRegulated"] = items });
            case OverdueReturnOutcome.ReasonRequired:
                throw new CodedException(EquipmentHttp.Conflict, OverdueReturnCodes.ReasonRequired,
                    $"Regulated items are overdue ({list}). Give the reason for the return ({min} to {max} characters).", new Dictionary<string, object?> { ["overdueRegulated"] = items });
            default:
                return new OverdueReturnDecision(assetId, site, outcome, items, reason?.Trim(), path, workOrderId, (string?)spec["notice"]);
        }
    }

    /// <summary>Run 13 R3 (FL19, FLT-42 AC1): a warned return: assets.returntoservice.warned (the items and the reason) and the class's notice to its audience.</summary>
    public async Task AnswerOverdueAsync(OverdueReturnDecision? decision, CancellationToken ct = default)
    {
        if (decision is not { Outcome: OverdueReturnOutcome.Warned }) return;
        await audit.WriteAsync(new AuditEntry(Wrenchwell.Modules.Assets.Contracts.FleetMaintenanceEvents.ReturnToServiceWarned, AssetService.RecordType, decision.AssetId, null,
            new
            {
                asset_id = decision.AssetId, path = decision.Path, work_order_id = decision.WorkOrderId, reason = decision.Reason,
                items = decision.Items.Select(i => new { kind = i.Kind, name = i.Name, due = i.DueLocalDate, hard_max = i.HardMaxLocalDate, days_overdue = i.DaysOverdue, ref_id = i.RefId }),
            }, decision.Reason, SiteId: decision.SiteId), ct);
        if (decision.NoticeType is { } notice && decision.SiteId is { } site)
        {
            var tag = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == decision.AssetId).Select(a => a.Tag).SingleAsync(ct);
            await audience.NotifyAudienceAsync(notice, site, new Dictionary<string, string> { ["asset"] = tag, ["items"] = decision.Items.Count.ToString(CultureInfo.InvariantCulture) },
                AssetService.RecordType, decision.AssetId, $"{notice}:{decision.AssetId:N}:{clock.UtcNow:yyyyMMddHHmmss}", null, ct);
        }
    }

    public async Task EnsureIdleReturnAsync(Guid assetId, Guid? siteId, CancellationToken ct = default)
    {
        var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(a => a.Id == assetId, ct);
        var site = siteId ?? (await structure.LocationAsync(asset.LocationId, ct))?.SiteId ?? throw new NotFoundException("Asset");
        var cls = await PackItems.ClassItemAsync(db, asset.AssetClassId, ct);
        if (cls is null || (string?)cls["idle_rule_set"] is null) return; // no gate data for this class
        var idle = await IdleSinceAsync(asset.Id, site, ct);
        // review fix cluster E (fixitems_r4 1): a return out of an out-of-service episode that did not begin idle asks nothing of this gate
        if (idle is null && asset.Status == AssetStatuses.OutOfService) return;
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        var required = idle is { } since ? await RequiredTiersAsync(cls, since, today, ct) : [];
        var inspections = (await InspectionsAsync(asset.Id, ct)).Select(i => i.Facts).ToList();
        var decision = ReturnToServiceGateRules.Decide(new ReturnGateFacts(required, idle, inspections, null, []));
        await AnswerAsync(asset.Id, site, decision, "status", null, await RefusalTextAsync(cls, decision, ct), ct);
    }

    public async Task EnsureWorkOrderReturnAsync(WorkOrderReturnFacts facts, CancellationToken ct = default)
    {
        await EnsureNoOpenOrderAsync(facts.AssetId, facts.SiteId, ct); // Run 13 R4 (FLT-48-AC2): an open order blocks every return path, no override
        await EnsureCalibrationPassedAsync(facts.AssetId, facts.SiteId, ct); // Run 15 R6 (FDA-28, F1616): out of calibration blocks the return, no override
        await AnswerWorkOrderReturnAsync(await DecideWorkOrderReturnAsync(facts, ct), ct);
    }

    public async Task<bool> WorkOrderReturnPassesAsync(WorkOrderReturnFacts facts, CancellationToken ct = default) => (await DecideWorkOrderReturnAsync(facts, ct)).Passes;

    /// <summary>Run 12 R6 cluster H (R4 delta 3): the decision once, with the refusal's words when it does not pass; nothing written.</summary>
    public async Task<WorkOrderReturnDecision> DecideWorkOrderReturnAsync(WorkOrderReturnFacts facts, CancellationToken ct = default)
    {
        if (await DecideCoreAsync(facts, ct) is not { } d) return new WorkOrderReturnDecision(facts, null, facts.SiteId, null); // nothing this gate asks
        return new WorkOrderReturnDecision(facts, d.Decision, d.Site, d.Decision.Passed ? null : await RefusalTextAsync(d.Class, d.Decision, ct));
    }

    public async Task AnswerWorkOrderReturnAsync(WorkOrderReturnDecision decided, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(decided);
        if (decided.Decision is not { } decision) return; // nothing this gate asks for the asset
        await AnswerAsync(decided.Facts.AssetId, decided.SiteId, decision, "work_order", decided.Facts.WorkOrderId, decided.RefusalText, ct);
    }

    /// <summary>The decision of a work-order return (no write); null when the gate asks nothing for the asset.</summary>
    private async Task<(ReturnGateDecision Decision, Guid? Site, JsonObject? Class)?> DecideCoreAsync(WorkOrderReturnFacts facts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var asset = await db.Set<Asset>().AsNoTracking().SingleAsync(a => a.Id == facts.AssetId, ct);
        var site = facts.SiteId ?? (await structure.LocationAsync(asset.LocationId, ct))?.SiteId;
        var cls = await PackItems.ClassItemAsync(db, asset.AssetClassId, ct);
        var confirmations = await ConfirmationsAsync(cls, facts.WorkOrderId, ct, facts.AssetId);
        var blocking = await BlockingTypesAsync(asset, ct);
        // review fix cluster E (fixitems_r4 1, Tier 1 candidate): the idle tiers of an episode that began idle (standby or mothballed, then out of
        // service) are asked on the work-order return too, counted from the original idle date
        DateOnly? idle = null;
        IReadOnlyList<string> required = [];
        List<GateInspection> inspections = [];
        if (site is { } at && (string?)cls?["idle_rule_set"] is not null && await IdleSinceAsync(asset.Id, at, ct) is { } since)
        {
            idle = since;
            required = await RequiredTiersAsync(cls, since, await R5Reads.LocalDateAsync(db, at, clock.UtcNow, ct), ct);
            if (required.Count > 0) inspections = [.. (await InspectionsAsync(asset.Id, ct)).Select(i => i.Facts)];
        }

        if (confirmations is null && blocking.Count == 0 && required.Count == 0) return null;
        var people = facts.Doers.Append(facts.SignerUserId).Distinct().ToList();
        var unqualified = new List<string>();
        if (blocking.Count > 0)
        {
            var today = site is { } s ? await R5Reads.LocalDateAsync(db, s, clock.UtcNow, ct) : DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
            var held = await db.Set<Qualification>().AsNoTracking().Where(q => people.Contains(q.UserId) && blocking.Contains(q.QualificationTypeId)).ToListAsync(ct);
            var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
            var endedFloor = QualificationEndedRule.CurrentEndedFloor(today); // Run 16 R3 (FX16-2): not held on the ended date (the shared rule)
            foreach (var person in people)
            {
                var ok = blocking.All(type => held.Any(q => q.UserId == person && q.QualificationTypeId == type && Wrenchwell.Modules.Identity.Contracts.QualificationHolding.NotWithdrawn.Contains(q.Status) /* Run 14 R6 (R6-1) */
                                                              && (q.IssuedOn == null || q.IssuedOn <= today) && (q.ExpiresOn == null || q.ExpiresOn >= today)
                                                              && (q.EndedOn == null || q.EndedOn >= endedFloor)));
                if (!ok) unqualified.Add(names.GetValueOrDefault(person) ?? person.ToString());
            }
        }

        return (ReturnToServiceGateRules.Decide(new ReturnGateFacts(required, idle, inspections, confirmations, unqualified)), site, cls);
    }

    public async Task<bool> InitialInspectionPendingAsync(Guid assetId, CancellationToken ct = default) =>
        await (from i in db.Set<InspectionInstance>().AsNoTracking()
               join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
               join t in db.Set<ChecklistTemplate>().AsNoTracking() on p.ChecklistTemplateId equals t.Id
               where i.AssetId == assetId && t.InspectionTier == InitialTier && i.State != InspectionSealed
               select i.Id).AnyAsync(ct);

    private const string InitialTier = "initial"; // ChecklistInspectionTiers.Initial

    // ------------------------------------------------------------------------------------------------ the data

    private Task<DateOnly?> IdleSinceAsync(Guid assetId, Guid siteId, CancellationToken ct) => IdlePeriods.CurrentAsync(db, assetId, siteId, ct);

    private async Task<IReadOnlyList<string>> RequiredTiersAsync(JsonObject? cls, DateOnly idleSince, DateOnly returnOn, CancellationToken ct)
    {
        if ((string?)cls?["idle_rule_set"] is not { } set) return [];
        var bands = await rules.TryGetAsync(set, BandsKey, returnOn, ct);
        if (bands?.Json is not { } json || JsonNode.Parse(json) is not JsonArray items) return [];
        var rule = new IdleInspectionRule([.. items.OfType<JsonObject>().Select(b => new IdleTierBand(
            (int?)b["min_months"] ?? 0, (int?)b["below_months"], [.. (b["tiers"] as JsonArray ?? []).Select(t => (string)t!)]))]);
        return IdleInspectionRules.RequiredTiers(rule, idleSince, returnOn);
    }

    private async Task<string?> RefusalTextAsync(JsonObject? cls, ReturnGateDecision decision, CancellationToken ct)
    {
        if (decision.Passed || decision.Code != EquipmentR12Codes.ReturnInspectionRequired || (string?)cls?["idle_rule_set"] is not { } set) return null;
        var text = (await rules.TryGetAsync(set, RefusalTextKey, null, ct))?.Text;
        return text?.Replace("{tiers}", string.Join(" and ", decision.Missing), StringComparison.Ordinal);
    }

    private async Task<List<(Guid Id, GateInspection Facts)>> InspectionsAsync(Guid assetId, CancellationToken ct)
    {
        var rows = await (from i in db.Set<InspectionInstance>().AsNoTracking()
                          join p in db.Set<PmSchedule>().AsNoTracking() on i.PmScheduleId equals p.Id
                          join t in db.Set<ChecklistTemplate>().AsNoTracking() on p.ChecklistTemplateId equals t.Id
                          where i.AssetId == assetId && t.InspectionTier != null && i.PerformedLocalDate != null
                          select new { i.Id, t.InspectionTier, i.PerformedLocalDate, i.Result, i.State }).ToListAsync(ct);
        return [.. rows.Select(r => (r.Id, new GateInspection(r.InspectionTier, r.PerformedLocalDate!.Value, r.Result == InspectionPass, r.State == InspectionSealed)))];
    }

    /// <summary>The confirmation items of the class's return confirmation template on the order (template step order); null when the class names none.</summary>
    /// <remarks>
    /// Run 15 R6 (FDA-16; spec Pack D R6 4.3): when the class item names no return_confirmation_template, the class_config_fallback of a live pack
    /// flag of the asset that names one is read (the content in force at the asset's site; data only, no pack or template literal here).
    /// </remarks>
    private async Task<IReadOnlyList<GateConfirmation>?> ConfirmationsAsync(JsonObject? cls, Guid workOrderId, CancellationToken ct, Guid? assetId = null)
    {
        var code = Wrenchwell.Data.JsonText.StringOrNull(cls, "return_confirmation_template"); // FX16-38
        if (code is null && assetId is { } a
            && await FlagConfigFallback.ForAssetAsync(db, a, ReturnConfirmationKey, ct, clock.UtcNow) is { } block)
            code = Wrenchwell.Data.JsonText.StringOrNull(block.Fallback, ReturnConfirmationKey);
        if (code is null) return null;
        var item = await PackItems.ByCodeAsync(db, "checklist_templates", code, ct);
        if (Wrenchwell.Data.JsonText.StringOrNull(item, "name") is not { } name) return null;
        var normalized = name.Trim().ToLower(CultureInfo.InvariantCulture);
        var template = await db.Set<ChecklistTemplate>().AsNoTracking().Where(t => t.Name.Trim().ToLower() == normalized).Select(t => new { t.Id, t.CurrentVersionId })
            .FirstOrDefaultAsync(ct);
        if (template?.CurrentVersionId is not { } version) return null;
        var labels = await db.Set<ChecklistTemplateStep>().AsNoTracking().Where(s => s.VersionId == version && s.RemovedAt == null).OrderBy(s => s.Sequence)
            .Select(s => s.Label).ToListAsync(ct);
        var steps = await db.Set<WorkOrderStep>().AsNoTracking().Where(s => s.WorkOrderId == workOrderId && s.SourceTemplateId == template.Id)
            .Select(s => new { s.Label, s.Result }).ToListAsync(ct);
        return [.. labels.Select(l => new GateConfirmation(l, steps.Any(s => s.Label == l && s.Result == StepPassed)))];
    }

    /// <summary>The qualification types required with enforcement block at signing on the asset's class or on a flag the asset carries.</summary>
    private async Task<List<Guid>> BlockingTypesAsync(Asset asset, CancellationToken ct)
    {
        var flags = await db.Set<AssetPackFlag>().AsNoTracking().Where(f => f.AssetId == asset.Id && f.ClearedAt == null).Select(f => f.PackFlagDefinitionId).ToListAsync(ct);
        var rows = await db.Set<QualificationRequirement>().AsNoTracking()
            .Where(r => r.RetiredAt == null && r.Enforcement == Block && r.SubjectId != null
                        && ((r.SubjectKind == SubjectClass && r.SubjectId == asset.AssetClassId) || (r.SubjectKind == SubjectFlag && flags.Contains(r.SubjectId!.Value))))
            .ToListAsync(ct);
        return [.. rows.Where(r => r.CheckAt.Contains(Signing)).Select(r => r.QualificationTypeId).Distinct()];
    }

    private async Task AnswerAsync(Guid assetId, Guid? siteId, ReturnGateDecision decision, string path, Guid? workOrderId, string? text, CancellationToken ct)
    {
        if (decision.Passed)
        {
            await audit.WriteAsync(new AuditEntry(AssetR12Events.ReturnToServiceGatePassed, AssetService.RecordType, assetId, null,
                new { asset_id = assetId, path, work_order_id = workOrderId }, null, SiteId: siteId), ct);
            return;
        }

        await refusals.WriteAsync(new AuditEntry(AssetR12Events.ReturnToServiceRefused, AssetService.RecordType, assetId, null,
            new { asset_id = assetId, path, work_order_id = workOrderId, code = decision.Code, missing = decision.Missing }, null, SiteId: siteId), ct);
        var message = text ?? decision.Code switch
        {
            EquipmentR12Codes.ReturnInspectionRequired => $"A {string.Join(" and ", decision.Missing)} inspection must be recorded before this asset is returned to service",
            EquipmentR12Codes.ReturnConfirmationIncomplete => "Confirm before the return to service: " + string.Join("; ", decision.Missing),
            _ => "A designated person must do the repair and sign the return. Not qualified: " + string.Join(", ", decision.Missing),
        };
        var key = decision.Code switch
        {
            EquipmentR12Codes.ReturnInspectionRequired => "missingTiers",
            EquipmentR12Codes.ReturnConfirmationIncomplete => "missingConfirmations",
            _ => "unqualified",
        };
        throw new CodedException(EquipmentHttp.Conflict, decision.Code!, message, new Dictionary<string, object?> { [key] = decision.Missing });
    }
}

/// <summary>
/// The idle date of an asset's current idle period (review fix cluster E, fixitems_r4 1 and 2): walking back from the latest status event past
/// the out-of-service events of the current episode (its start and its reason changes), the idle event before them (standby or mothballed)
/// gives the date: its stored idle_since, else the site-local date of the move. Null when the asset is not idle and its current episode (if
/// any) did not begin idle. So an idle asset put out of service keeps its original idle date for the return-to-service tiers.
/// </summary>
internal static class IdlePeriods
{
    public static async Task<DateOnly?> CurrentAsync(AppDbContext db, Guid assetId, Guid siteId, CancellationToken ct)
    {
        var events = db.Set<AssetStatusEvent>().AsNoTracking().Where(x => x.AssetId == assetId)
            .OrderByDescending(x => x.EffectiveAt).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.ToStatus, x.IdleSince, x.EffectiveAt }).AsAsyncEnumerable();
        (string ToStatus, DateOnly? IdleSince, DateTimeOffset EffectiveAt)? before = null;
        await foreach (var e in events.WithCancellation(ct))
        {
            if (e.ToStatus == AssetStatuses.OutOfService) continue;
            before = (e.ToStatus, e.IdleSince, e.EffectiveAt);
            break; // the reader is closed before the next query on this context
        }

        if (before is not { } idle || idle.ToStatus is not (AssetStatuses.Standby or AssetStatuses.Mothballed)) return null;
        return idle.IdleSince ?? await R5Reads.LocalDateAsync(db, siteId, idle.EffectiveAt, ct);
    }
}
