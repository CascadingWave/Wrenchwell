using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R7 (FDA-36, FDA-40, FDA-41): set by the Food routes around their keyed create, so the Food record hook knows the write-once fields
/// (source_kind, source_id and the review record's subject fields) come from the route and never from a request that carries them. Scoped.
/// </summary>
public sealed class FoodRouteScope
{
    public bool FromRoute { get; private set; }

    public async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var was = FromRoute;
        FromRoute = true;
        try
        {
            return await work();
        }
        finally
        {
            FromRoute = was;
        }
    }
}

/// <summary>Run 15 R7: shared reads of the Food action and review routes (fields, layouts, sites, the record answer).</summary>
internal static class FoodRecords
{
    public const string SourceKindField = "source_kind";
    public const string SourceIdField = "source_id";
    public const string FoundAtField = "found_at";

    /// <summary>Run 15 R8 (FDA-46): the layouts' late reason field (occurrence reason_field).</summary>
    public const string LateReasonField = "late_reason";
    public const string TriggerKindField = "trigger_kind";

    public const string SourceStep = "step";
    public const string SourceCalibration = "calibration";
    public const string SourcePackRecord = "pack_record";

    public static readonly string[] SourceKinds = [SourceStep, SourceCalibration, SourcePackRecord];

    /// <summary>The pack record link kind each source kind is linked with (M279).</summary>
    public static string LinkKindOf(string sourceKind) => sourceKind switch
    {
        SourceStep => Run15R7Values.LinkWorkOrderStep,
        SourceCalibration => Run15R7Values.LinkCalibrationRecord,
        _ => Run12SafetyValues.LinkPackRecord,
    };

    public static Dictionary<string, string?> Fields(string? json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json) || JsonNode.Parse(json) is not JsonObject o) return result;
        foreach (var (k, v) in o) result[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : v?.ToJsonString();
        return result;
    }

    public static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The layout object of a record's own layout version (null when the type has none).</summary>
    public static JsonObject? LayoutOf(RecordType type, int? layoutVersion)
    {
        if (string.IsNullOrWhiteSpace(type.Layouts) || JsonNode.Parse(type.Layouts) is not JsonArray all) return null;
        var layouts = all.OfType<JsonObject>().ToList();
        return layoutVersion is { } v ? layouts.FirstOrDefault(l => (int?)l["layout_version"] == v) : layouts.LastOrDefault();
    }

    public static IReadOnlyList<string> Strings(JsonNode? n) => n is JsonArray a ? [.. a.Select(x => (string?)x).OfType<string>()] : [];

    public static async Task<FoodRecordAnswer> AnswerAsync(AppDbContext db, Guid id, bool created, CancellationToken ct)
    {
        var r = await (from p in db.Set<PackRecord>().AsNoTracking()
                       join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                       where p.Id == id
                       select new { p.Id, t.Code, p.Status, p.SiteId, p.SourceRef, p.Fields }).SingleAsync(ct);
        var f = Fields(r.Fields);
        return new FoodRecordAnswer(r.Id, r.Code, r.Status, r.SiteId, r.SourceRef, f.GetValueOrDefault(SourceKindField),
            Guid.TryParse(f.GetValueOrDefault(SourceIdField), out var s) ? s : null, created);
    }

    /// <summary>The refusal of a non-person caller (or a person through an import, rule, sync, AI or system source): one required row in its own unit, then 403.</summary>
    public static async Task RefuseNonPersonAsync(IActorContext actor, IRefusalAudit refusals, string refusedEvent, string entityType, Guid entityId, object payload, CancellationToken ct)
    {
        if (RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source)) return;
        await refusals.WriteRequiredOrFailAsync(new AuditEntry(refusedEvent, entityType, entityId, null, payload), ct);
        throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
    }
}

/// <summary>
/// Run 15 R7 (FDA-41; spec Pack D R7 4.7; PD28, R7-7, RC14): a corrective action or correction DRAFTED from a source after a person confirms the
/// offer. Nothing else creates one: a failed step, an approved out-of-tolerance calibration, a broken-part record or a finding on its own creates
/// zero records. Every write goes through the regulated actor gate (RegulatedActorGate on the keyed create and the link); a caller that is not a
/// person acting directly is refused first, with one food.action.draft_refused row in its own unit (403). The source is resolved under RLS and
/// the caller's pack_records.create sites (another organization's or an invisible id: the same 404 as an unknown id); a source that does not offer
/// the type is 422 draft_not_offered; the pack off at the site is the activity guard's refusal. The draft is keyed by its source and type
/// (source_ref draft:&lt;kind&gt;:&lt;id&gt;:&lt;type&gt;), so replays and two confirms at once give one record and one food.action.draft_created
/// row. The draft carries the trigger kind (from the source), the source's occurred-at and the write-once source fields, never text the product
/// writes about what happened; it is linked to its source and its asset.
/// </summary>
public sealed class PackRecordDraftFromService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IPackActivityGuard activity, IKeyedPackRecords keyed,
    IAuditWriter audit, IRefusalAudit refusals, FoodRouteScope scope, IClock clock,
    IRecordVisibility visibility, // Run 15 G4 (OR37-6): the role hidden-record-type mask of the by-source list
    IPackSwitches switches) // Run 16 R5 (FX16-46): the offers list answers only the types whose pack is on at the source's site
{
    /// <summary>
    /// Run 16 R3 (FX16-8, C1, F1814): whether a record found at <paramref name="foundAt"/> and entered at <paramref name="now"/> is late at the site,
    /// with the same rule and margin as the record's occurrence block (food.late_margin_minutes for the site and date; an unresolved margin is NOT
    /// late, as PackRecordService treats it), so the late_reason field and the row's late_entry column never disagree.
    /// </summary>
    private Task<bool> LateAsync(Guid siteId, DateTimeOffset foundAt, DateTimeOffset now, CancellationToken ct) => FoodLate.LateAsync(db, siteId, foundAt, now, ct);

    private const string SourceEntity = "Source";
    private const int KeyMax = 120;

    /// <summary>422: the source does not offer the record type (a passed step, a passing calibration, a record whose layout lists no such offer).</summary>
    public const string DraftNotOffered = "draft_not_offered";

    public async Task<FoodRecordAnswer> DraftFromAsync(DraftFromRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await FoodRecords.RefuseNonPersonAsync(actor, refusals, FoodEvents.DraftRefused, "pack_record", req.SourceId ?? Guid.Empty,
            new
            {
                actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "draft_from", source_kind = req.SourceKind, source_id = req.SourceId,
                record_type = req.RecordTypeCode, code = RegulatedActorGuard.Code,
            }, ct);
        var kind = req.SourceKind?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (kind is null || !FoodRecords.SourceKinds.Contains(kind)) errors["sourceKind"] = ["Choose the source: step, calibration or pack_record."];
        if (req.SourceId is not { } sourceId || sourceId == Guid.Empty) errors["sourceId"] = ["Name the source."];
        var type = req.RecordTypeCode?.Trim();
        if (string.IsNullOrEmpty(type)) errors["recordTypeCode"] = ["Choose the record type offered."];
        if (req.ClientRecordKey is { Length: > KeyMax }) errors["clientRecordKey"] = [$"Keep the record key to {KeyMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        var source = await SourceAsync(kind!, req.SourceId!.Value, ct) ?? throw new NotFoundException(SourceEntity);
        if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.Create, source.SiteId)) throw new NotFoundException(SourceEntity);
        if (!source.Offers.Contains(type!, StringComparer.Ordinal))
            throw new CodedException(422, DraftNotOffered, "This source does not offer that record. Choose one of the records it offers.",
                new Dictionary<string, object?> { ["offered"] = source.Offers });
        var recordType = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == type).Select(t => new { t.Code, t.Name, t.PackCode }).SingleOrDefaultAsync(ct)
                         ?? throw new CodedException(422, DraftNotOffered, "This record type is not installed.");
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == recordType.PackCode).Select(p => (Guid?)p.Id).SingleOrDefaultAsync(ct)
                     ?? throw new CodedException(422, DraftNotOffered, "This record type is not installed.");
        await activity.EnsureActiveAsync(packId, source.SiteId, ct);

        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [FoodRecords.FoundAtField] = FoodRecords.Iso(source.OccurredAt ?? clock.UtcNow), [FoodRecords.SourceKindField] = kind, [FoodRecords.SourceIdField] = source.Id.ToString(),
        };
        // Run 15 R8 (FDA-46): a draft keeps the source's time as its found-at; when a person confirms the offer after the late margin, the record is a
        // late entry and states why in fact. Run 16 R3 (FX16-8, C1): stored ONLY when late (was unconditional), so the field and the row agree
        var confirmedAt = clock.UtcNow;
        if (await LateAsync(source.SiteId, source.OccurredAt ?? confirmedAt, confirmedAt, ct))
            fields[FoodRecords.LateReasonField] = Trim($"Opened from the {kind} recorded at {FoodRecords.Iso(source.OccurredAt ?? confirmedAt)} when a person confirmed the offer.", 500);
        if (type == FoodPack.CorrectiveActionType) fields[FoodRecords.TriggerKindField] = source.TriggerKind;
        var sourceRef = $"draft:{kind}:{source.Id}:{type}";
        var made = await scope.RunAsync(() => keyed.GetOrCreateAsync(new KeyedPackRecordRequest(type!, source.SiteId, source.AssetId, Trim($"{recordType.Name} (draft from {source.Label})", 200),
            fields, sourceRef), ct));
        if (made.Created)
        {
            await keyed.LinkAsync(made.Id, FoodRecords.LinkKindOf(kind!), source.Id, "trigger", ct);
            if (source.AssetId is { } asset) await keyed.LinkAsync(made.Id, Run12SafetyValues.LinkAsset, asset, null, ct);
            await audit.WriteAsync(new AuditEntry(FoodEvents.DraftCreated, "pack_record", made.Id, null,
                new
                {
                    record_type = type, source_kind = kind, source_id = source.Id, source_ref = sourceRef, trigger_kind = fields.GetValueOrDefault(FoodRecords.TriggerKindField),
                    asset_id = source.AssetId, client_record_key = req.ClientRecordKey,
                }, null, SiteId: source.SiteId), ct);
        }

        return await FoodRecords.AnswerAsync(db, made.Id, made.Created, ct);
    }

    /// <summary>
    /// Run 15 R7 (FDA-41; spec 4.7 step 6): the records opened from a source ("Records opened from this"): open links of the source's link kind to it,
    /// on records the caller views at their site (pack_records.view). Another organization's id or an id the caller cannot see lists nothing.
    /// Run 15 G4 (OR37-6): a record type hidden from the caller's roles is never listed; both filters run in the query before the 200 cap.
    /// </summary>
    public async Task<IReadOnlyList<SourceRecordView>> BySourceAsync(string? kind, Guid? id, CancellationToken ct = default)
    {
        var k = kind?.Trim();
        if (k is null || !FoodRecords.SourceKinds.Contains(k)) throw new ValidationException("kind", "Choose the source: step, calibration or pack_record.");
        if (id is not { } target || target == Guid.Empty) throw new ValidationException("id", "Name the source.");
        var linkKind = FoodRecords.LinkKindOf(k);
        var sites = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor($"{Areas.PackRecords}.{Actions.View}");
        if (sites is null) return [];
        // Run 15 G4 (OR37-6): the visible sites and the record types hidden from the caller's roles (IRecordVisibility, as the exports and the
        // inspection packet) are filtered in the query, before the 200 cap, so records the caller cannot see never use up the cap
        var all = sites.AllSites;
        var siteIds = sites.SiteIds.ToList();
        var hidden = (await visibility.HiddenTypesForAsync(actor.ActorId, ct)).ToList();
        var rows = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                          join r in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals r.Id
                          join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                          where l.LinkKind == linkKind && l.TargetId == target && l.EndedAt == null
                                && (all || siteIds.Contains(r.SiteId)) && !hidden.Contains(t.Code)
                          orderby r.CreatedAt, r.Id
                          select new { r.Id, t.Code, t.Name, r.Title, r.Status, r.SiteId, l.LinkKind, l.Role, r.CreatedAt }).Take(200).ToListAsync(ct);
        return [.. rows.Select(r => new SourceRecordView(r.Id, r.Code, r.Name, r.Title, r.Status, r.SiteId, r.LinkKind, r.Role, r.CreatedAt))];
    }

    /// <summary>
    /// Run 16 R5 (FX16-46, spec R5 4.15; SA-R16-27): what a source offers to draft, decided by the SAME rule as draft-from (<see cref="SourceAsync"/>),
    /// read only. The caller needs pack_records.view at the source's site: an unknown id, another organization's id and a source at a site the
    /// caller cannot view answer the same unknown-id 404. Each offered type is listed only while its pack is on at the source's site (so a
    /// calibration offers nothing once Food is off there) and only when the type is not hidden from the caller's roles. Creates nothing.
    /// </summary>
    public async Task<IReadOnlyList<SourceOfferView>> OffersAsync(string? kind, Guid? id, CancellationToken ct = default)
    {
        var k = kind?.Trim();
        if (k is null || !FoodRecords.SourceKinds.Contains(k)) throw new ValidationException("kind", "Choose the source: step, calibration or pack_record.");
        if (id is not { } target || target == Guid.Empty) throw new ValidationException("id", "Name the source.");
        var source = await SourceAsync(k, target, ct) ?? throw new NotFoundException(SourceEntity);
        if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.View, source.SiteId)) throw new NotFoundException(SourceEntity);
        if (source.Offers.Count == 0) return [];
        var hidden = await visibility.HiddenTypesForAsync(actor.ActorId, ct);
        var codes = source.Offers.Where(c => !hidden.Contains(c)).ToList();
        var types = await db.Set<RecordType>().AsNoTracking().Where(t => codes.Contains(t.Code)).Select(t => new { t.Code, t.Name, t.PackCode }).ToListAsync(ct);
        var offers = new List<SourceOfferView>();
        foreach (var code in codes)
        {
            var type = types.FirstOrDefault(t => t.Code == code);
            if (type?.PackCode is not { } packCode || !await switches.IsActiveAsync(packCode, source.SiteId, ct)) continue;
            offers.Add(new SourceOfferView(type.Code, type.Name, DraftFromUrl));
        }

        return offers;
    }

    /// <summary>The route a confirmed offer posts to.</summary>
    public const string DraftFromUrl = "/api/v1/pack-records/draft-from";

    private sealed record Source(Guid Id, Guid SiteId, Guid? AssetId, DateTimeOffset? OccurredAt, string TriggerKind, string Label, IReadOnlyList<string> Offers);

    /// <summary>The source under RLS with what it offers (an empty list when it offers nothing), or null for an unknown or invisible id.</summary>
    private async Task<Source?> SourceAsync(string kind, Guid id, CancellationToken ct)
    {
        switch (kind)
        {
            case FoodRecords.SourceStep:
            {
                var step = await db.Set<WorkOrderStep>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
                if (step is null) return null;
                var site = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == step.WorkOrderId).Select(w => (Guid?)w.SiteId).SingleOrDefaultAsync(ct);
                if (site is null) return null;
                Guid? asset = step.WorkOrderAssetId is { } line
                    ? await db.Set<WorkOrderAsset>().AsNoTracking().Where(l => l.Id == line).Select(l => (Guid?)l.AssetId).SingleOrDefaultAsync(ct)
                    : null;
                var failedOrSkipped = step.Result is "failed" or "skipped";
                IReadOnlyList<string> offers = failedOrSkipped ? await PackStepItems.OffersAsync(db, step, ct) : [];
                return new Source(step.Id, site.Value, asset, step.OccurredAt ?? step.RecordedAt, step.Result == "skipped" ? "skipped_release_step" : "failed_step",
                    "a step", offers);
            }

            case FoodRecords.SourceCalibration:
            {
                var r = await db.Set<CalibrationRecord>().AsNoTracking().Where(x => x.Id == id)
                    .Select(x => new { x.Id, x.AssetId, x.State, x.Result, x.OccurredAt, x.ApprovedAt, x.Number }).SingleOrDefaultAsync(ct);
                if (r is null) return null;
                var location = await db.Set<Asset>().AsNoTracking().Where(a => a.Id == r.AssetId).Select(a => (Guid?)a.LocationId).SingleOrDefaultAsync(ct);
                if (location is null || await FoodPack.SiteOfAsync(db, location.Value, ct) is not { } site) return null;
                var outOfTolerance = r.State == Run5R4Values.CalibrationApproved && r.Result is Run5R4Values.ResultFail or Run5R4Values.ResultAdjusted;
                return new Source(r.Id, site, r.AssetId, r.OccurredAt ?? r.ApprovedAt, "calibration", "calibration " + r.Number, outOfTolerance ? FoodPack.ActionTypes : []);
            }

            default:
            {
                var r = await (from p in db.Set<PackRecord>().AsNoTracking()
                               join t in db.Set<RecordType>().AsNoTracking() on p.RecordTypeId equals t.Id
                               where p.Id == id
                               select new { p.Id, p.SiteId, p.AssetId, p.OccurredAt, p.CreatedAt, p.LayoutVersion, p.Fields, Type = t }).SingleOrDefaultAsync(ct);
                if (r is null) return null;
                // Run 16 R4 (FX16-25): a draft opens only from a record the person can SEE: its type not hidden from their roles and
                // pack_records.view at its site; otherwise the unknown-source 404 (the same answer as an unknown id)
                if ((await visibility.HiddenTypesForAsync(actor.ActorId, ct)).Contains(r.Type.Code)) return null;
                if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.View, r.SiteId)) return null;
                var offers = new List<string>(FoodRecords.Strings(FoodRecords.LayoutOf(r.Type, r.LayoutVersion)?["draft_offers"]));
                // R7-7: the R5 broken-part layout (version 1, already loaded) predates the key; its offer is the Food pack's own (FDA-11-AC1)
                if (r.Type.Code == FoodPack.BrokenPartType) offers.AddRange(FoodPack.ActionTypes);
                var trigger = r.Type.Code == FoodPack.BrokenPartType ? "broken_part" : r.Type.Code == FoodPack.ReviewType ? "review_finding" : "other";
                // a review record offers its draft only once it recorded a finding (a reviewed result offers nothing)
                if (r.Type.Code == FoodPack.ReviewType && FoodRecords.Fields(r.Fields).GetValueOrDefault("result") != "finding") offers.Clear();
                return new Source(r.Id, r.SiteId, r.AssetId, r.OccurredAt ?? r.CreatedAt, trigger, "a record", [.. offers.Distinct(StringComparer.Ordinal)]);
            }
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>
/// Run 15 R7 (FDA-40; spec Pack D R7 4.9; PD28, RC16, Ruling R7-2): a person reclassifies a correction into a corrective action or back, with a
/// reason of 10 to 1000 characters. A caller that is not a person acting directly is refused FIRST with one food.action.reclassify_refused row in
/// its own unit (403); the record is resolved under RLS and the caller's view sites (else the unknown-id 404); food.reclassify at its site (403
/// otherwise). A reclassified record is sealed (409 record_sealed_regulated, with the addendum path). The target is created ONCE per source
/// (source_ref reclassify:&lt;id&gt;) through the keyed create (the regulated actor gate, RegulatedActorGate), copying found_at, what was found or
/// happened, the product and lot and the write-once source fields (decision and verification fields are never copied), the source's links, and a
/// pack_record link both ways. An OPEN source moves to reclassified (closing, sealed); a CLOSED source keeps its status and gets a dated note
/// addendum (it is never reopened). food.action.reclassified names both records, the reason and the operation key; both records stay readable.
/// </summary>
public sealed class PackRecordReclassifyService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IPackActivityGuard activity, IKeyedPackRecords keyed,
    IAuditWriter audit, IRefusalAudit refusals, FoodRouteScope scope, IClock clock)
{
    private const string RecordEntity = "Pack record";
    private const int ReasonMin = 10;
    private const int ReasonMax = 1000;
    private const int KeyMax = 120;

    /// <summary>422: only a correction becomes a corrective action, and back.</summary>
    public const string ReclassifyNotAllowed = "reclassify_not_allowed";

    /// <summary>The fields a target takes from its source (the source's name to the target's).</summary>
    private static readonly Dictionary<string, string> CopyToCorrectiveAction = new(StringComparer.Ordinal)
    {
        [FoodRecords.FoundAtField] = FoodRecords.FoundAtField, ["what_found"] = "what_happened", ["product_lot"] = "product_lot", [FoodRecords.SourceKindField] = FoodRecords.SourceKindField,
        [FoodRecords.SourceIdField] = FoodRecords.SourceIdField, ["late_reason"] = "late_reason",
    };

    private static readonly Dictionary<string, string> CopyToCorrection = new(StringComparer.Ordinal)
    {
        [FoodRecords.FoundAtField] = FoodRecords.FoundAtField, ["what_happened"] = "what_found", [FoodRecords.SourceKindField] = FoodRecords.SourceKindField,
        [FoodRecords.SourceIdField] = FoodRecords.SourceIdField, ["late_reason"] = "late_reason",
    };

    public async Task<FoodRecordAnswer> ReclassifyAsync(Guid id, ReclassifyRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        await FoodRecords.RefuseNonPersonAsync(actor, refusals, FoodEvents.ReclassifyRefused, "pack_record", id,
            new { actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, action = "reclassify", record_id = id, to_record_type = req.ToRecordType, code = RegulatedActorGuard.Code }, ct);
        var row = await db.Set<PackRecord>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) ?? throw new NotFoundException(RecordEntity);
        var me = await access.ForUserAsync(actor.ActorId, null, ct);
        if (!me.HasForSite(Areas.PackRecords, Actions.View, row.SiteId)) throw new NotFoundException(RecordEntity);
        if (!me.HasForSite(Areas.Food, Actions.Reclassify, row.SiteId)) throw new ForbiddenException("Reclassifying a record needs the food reclassify permission at its site.");
        var reason = req.Reason?.Trim();
        var key = req.ClientOperationKey?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (reason is null || reason.Length is < ReasonMin or > ReasonMax) errors["reason"] = [$"Say why, in {ReasonMin} to {ReasonMax} characters."];
        if (key is { Length: > KeyMax }) errors["clientOperationKey"] = [$"Keep the key to {KeyMax} characters."];
        var toType = req.ToRecordType?.Trim();
        if (string.IsNullOrEmpty(toType)) errors["toRecordType"] = ["Choose the record type to reclassify to."];

        // the record row is locked: a reclassify and a close (or a second reclassify) at once are decided one after the other
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM app.pack_record WHERE id = {id} FOR UPDATE", ct);
        row = await db.Set<PackRecord>().AsNoTracking().SingleAsync(r => r.Id == id, ct);
        var type = await db.Set<RecordType>().AsNoTracking().SingleAsync(t => t.Id == row.RecordTypeId, ct);
        var sourceRef = $"reclassify:{id}";
        if (row.Status == FoodPack.ReclassifiedStatus)
        {
            // a replay of the reclassification that sealed it answers its target; any other reclassify of a sealed record is refused
            if (key is not null && await keyed.FindAsync(Other(type.Code) ?? string.Empty, sourceRef, ct) is { } done && await SameOperationAsync(id, key, ct))
                return await FoodRecords.AnswerAsync(db, done, false, ct);
            throw Sealed(id);
        }

        if (errors.Count > 0) throw new ValidationException(errors);
        if (Other(type.Code) is not { } expected || toType != expected)
            throw new CodedException(422, ReclassifyNotAllowed, "A correction can be reclassified as a corrective action, and a corrective action as a correction; nothing else.");
        if (await keyed.FindAsync(toType, sourceRef, ct) is { } existing) return await FoodRecords.AnswerAsync(db, existing, false, ct);
        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == type.PackCode).Select(p => p.Id).SingleAsync(ct);
        await activity.EnsureActiveAsync(packId, row.SiteId, ct);

        var from = FoodRecords.Fields(row.Fields);
        var map = toType == FoodPack.CorrectiveActionType ? CopyToCorrectiveAction : CopyToCorrection;
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (src, dst) in map)
            if (from.GetValueOrDefault(src) is { Length: > 0 } v) fields[dst] = v;
        if (toType == FoodPack.CorrectiveActionType) fields[FoodRecords.TriggerKindField] = TriggerOf(from.GetValueOrDefault(FoodRecords.SourceKindField));
        // Run 15 R8 (FDA-46): the new record keeps the original found-at; reclassified after the late margin it is a late entry and states why in fact
        // Run 16 R3 (FX16-8, C1): late is decided at reclassification time from the kept found-at; not late = no reason (a copied one is dropped)
        var foundAt = DateTimeOffset.TryParse(fields.GetValueOrDefault(FoodRecords.FoundAtField), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var f) ? f : clock.UtcNow;
        if (!await FoodLate.LateAsync(db, row.SiteId, foundAt, clock.UtcNow, ct)) fields.Remove(FoodRecords.LateReasonField);
        else if (!fields.ContainsKey(FoodRecords.LateReasonField))
            fields[FoodRecords.LateReasonField] = $"Reclassified from record {row.Id:D} by a person; the found-at is the original record's.";
        var targetName = await db.Set<RecordType>().AsNoTracking().Where(t => t.Code == toType).Select(t => t.Name).SingleAsync(ct);
        var made = await scope.RunAsync(() => keyed.GetOrCreateAsync(new KeyedPackRecordRequest(toType, row.SiteId, row.AssetId,
            Trim($"{targetName} (reclassified from {row.Title})", 200), fields, sourceRef) { LocationNodeId = row.LocationNodeId }, ct));
        if (!made.Created) return await FoodRecords.AnswerAsync(db, made.Id, false, ct);

        // the source's open links follow the target; then the two records name each other
        var links = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == id && l.EndedAt == null).Select(l => new { l.LinkKind, l.TargetId, l.Role }).ToListAsync(ct);
        foreach (var l in links.Where(l => !(l.LinkKind == Run12SafetyValues.LinkPackRecord && l.TargetId == made.Id)))
            await keyed.LinkAsync(made.Id, l.LinkKind, l.TargetId, l.Role, ct);
        await keyed.LinkAsync(made.Id, Run12SafetyValues.LinkPackRecord, id, "reclassified_from", ct);
        var open = row.ClosedAt is null;
        if (open)
        {
            await keyed.LinkAsync(id, Run12SafetyValues.LinkPackRecord, made.Id, "reclassified_to", ct);
            await keyed.SealInModuleStatusAsync(id, FoodPack.ReclassifiedStatus, reason!, ct);
        }
        else
        {
            await keyed.AddNoteAddendumAsync(id, $"Reclassified to {targetName} {made.Id}: {reason}", ct);
        }

        await audit.WriteAsync(new AuditEntry(FoodEvents.Reclassified, "pack_record", id, new { record_type = type.Code, status = row.Status },
            new
            {
                source_record_id = id, source_title = row.Title, source_record_type = type.Code, target_record_id = made.Id, target_record_type = toType, source_was_closed = !open,
                client_operation_key = key,
            }, reason, SiteId: row.SiteId), ct);
        return await FoodRecords.AnswerAsync(db, made.Id, true, ct);
    }

    private async Task<bool> SameOperationAsync(Guid id, string key, CancellationToken ct) =>
        (await db.Set<AuditEvent>().AsNoTracking().Where(e => e.Action == FoodEvents.Reclassified && e.EntityId == id).Select(e => e.NewValue).ToListAsync(ct))
        .Any(v => v is not null && JsonNode.Parse(v)?["client_operation_key"]?.GetValue<string>() == key);

    private static string? Other(string code) => code == FoodPack.CorrectionType ? FoodPack.CorrectiveActionType : code == FoodPack.CorrectiveActionType ? FoodPack.CorrectionType : null;

    private static string TriggerOf(string? sourceKind) => sourceKind switch
    {
        FoodRecords.SourceStep => "failed_step",
        FoodRecords.SourceCalibration => "calibration",
        _ => "other",
    };

    private static CodedException Sealed(Guid id) => new(409, PackRecordCodes.SealedRegulated, "This record was reclassified and is sealed. Add a dated addendum with a reason instead.",
        new Dictionary<string, object?> { ["addendumPath"] = $"/api/v1/pack-records/{id}/addenda" });

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>
/// Run 15 R7 (FDA-36, FDA-39, FDA-40, FDA-41; spec 3.2 to 3.4): the record hook of the three R7 types. The write-once source fields (and the review
/// record's subject fields) are written by the Food routes only: a generic create carrying them is 422, and a review record is never created by
/// the generic create. An edit of a review record: a finding needs its text (422 finding_text_required); reviewed_by is the person reviewing
/// (another person is 422). Nothing is written here.
/// </summary>
public sealed class FoodRecordHook(FoodRouteScope scope, IActorContext actor) : IPackRecordTypeHook
{
    public const string FindingTextRequired = "finding_text_required";
    public const string RouteFieldsRefused = "route_fields_refused";

    private static readonly string[] Types = [FoodPack.CorrectiveActionType, FoodPack.CorrectionType, FoodPack.ReviewType];
    private static readonly string[] RouteFields = [FoodRecords.SourceKindField, FoodRecords.SourceIdField, "reviewed_kind", "reviewed_id", "review_task_id"];

    public bool Handles(string recordTypeCode) => Types.Contains(recordTypeCode, StringComparer.Ordinal);

    public Task<string?> PrepareCreateAsync(PackRecordHookContext c, Dictionary<string, string?> fields, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(fields);
        if (scope.FromRoute) return Task.FromResult<string?>(null);
        if (c.RecordTypeCode == FoodPack.ReviewType)
            throw new CodedException(422, RouteFieldsRefused, "A review record is opened from its review task (POST /api/v1/food/review-tasks/{taskId}/record).");
        if (RouteFields.FirstOrDefault(f => !string.IsNullOrWhiteSpace(fields.GetValueOrDefault(f))) is { } sent)
            throw new CodedException(422, RouteFieldsRefused, $"{sent} is written once by the record's own route, never by a create.",
                new Dictionary<string, object?> { ["field"] = sent });
        return Task.FromResult<string?>(null);
    }

    public Task PrepareEditAsync(PackRecordHookContext c, IReadOnlyDictionary<string, string?> before, Dictionary<string, string?> after, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (c.RecordTypeCode != FoodPack.ReviewType) return Task.CompletedTask;
        if (after.GetValueOrDefault("reviewed_by") is { Length: > 0 } by && by != before.GetValueOrDefault("reviewed_by") && by != actor.ActorId.ToString())
            throw new CodedException(422, PackRecordCodes.FieldsInvalid, "The reviewer is the person who reviews and signs; it is not set to another person.",
                new Dictionary<string, object?> { ["field"] = "reviewed_by" });
        if (after.GetValueOrDefault("result") == "finding" && string.IsNullOrWhiteSpace(after.GetValueOrDefault("finding_text")))
            throw new CodedException(422, FindingTextRequired, "Say what the finding is.", new Dictionary<string, object?> { ["field"] = "finding_text" });
        return Task.CompletedTask;
    }

    /// <summary>A review record is signed only with its result (and a finding with its text): the lock's required fields say the rest.</summary>
    public Task<IReadOnlyDictionary<string, string?>?> PrepareFinalSignAsync(PackRecordHookContext c, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.RecordTypeCode == FoodPack.ReviewType && c.Fields.GetValueOrDefault("result") == "finding" && string.IsNullOrWhiteSpace(c.Fields.GetValueOrDefault("finding_text")))
            throw new CodedException(422, FindingTextRequired, "Say what the finding is.", new Dictionary<string, object?> { ["field"] = "finding_text" });
        return Task.FromResult<IReadOnlyDictionary<string, string?>?>(null);
    }
}

/// <summary>Run 16 R3 (FX16-8, C1, F1814): the late test of a Food record, the same rule and margin as its occurrence block.</summary>
internal static class FoodLate
{
    private const string MarginSetting = "food.late_margin_minutes";

    /// <summary>Late when the site's food.late_margin_minutes (for the site's date) is resolved and exceeded; an unresolved margin is NOT late.</summary>
    public static async Task<bool> LateAsync(AppDbContext db, Guid siteId, DateTimeOffset foundAt, DateTimeOffset now, CancellationToken ct)
    {
        var margin = (await PackSettingReads.NowAsync(db, FoodPack.Code, siteId, MarginSetting, now, ct)).Int;
        return margin is { } minutes && PackOccurrenceRule.IsLate(foundAt, now, minutes);
    }
}
