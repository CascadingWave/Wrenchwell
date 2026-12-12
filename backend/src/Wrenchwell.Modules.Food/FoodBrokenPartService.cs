using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Food.Contracts;
using Wrenchwell.Modules.Notifications.Contracts;
using Wrenchwell.Modules.Retention.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Food;

/// <summary>
/// Run 15 R5 (FDA-11, spec Pack D R5 3.6, 4.7; D5, PD28): the broken or missing part record food_broken_part (a regulated pack record of the Food
/// pack: a person only, addenda after close). An unknown asset, another organization's, or one at a site where the caller holds no
/// pack_records.create answers the unknown-id 404 first; a non-person actor (or a person through an import, rule, sync, AI or system source) is
/// refused 403 regulated_action_person_only with one food.brokenpart.refused row in its own unit; the pack off at the site answers 404; an asset
/// carrying neither the food-contact surface nor the food-area flag answers 422. The record is created once per client record key (its
/// write-once source_ref; a replay answers it, Created false), linked to the work order when one is named, noticed to the food safety audience
/// once (dedupe key the record id) and audited food.brokenpart.recorded. The answer OFFERS a corrective action draft that needs a person's
/// confirmation; nothing else is created here (the draft itself is R7). No field says food was affected: the product records, never judges.
/// </summary>
public sealed class FoodBrokenPartService(AppDbContext db, IActorContext actor, IAccessEvaluator access, IPackSwitches switches, IPackActivityGuard activity,
    IKeyedPackRecords keyed, IAudienceNotifier audience, IAuditWriter audit, IRefusalAudit refusals)
{
    private const int PartMin = 3;
    private const int PartMax = 200;
    private const int NoteMax = 500;
    private const int KeyMax = 120;
    private static readonly string[] Kinds = ["broken", "missing"];

    public async Task<(BrokenPartView View, bool Created)> RecordAsync(RecordBrokenPart req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var asset = req.AssetId is { } assetId
            ? await db.Set<Asset>().AsNoTracking().Where(a => a.Id == assetId).Select(a => new { a.Id, a.Tag, a.LocationId }).SingleOrDefaultAsync(ct)
            : null;
        if (asset is null) throw new NotFoundException("Asset");
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(FoodEvents.BrokenPartRefused, "asset", asset.Id, null,
                new { record_type = FoodPack.BrokenPartType, asset_id = asset.Id, actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = RegulatedActorGuard.Code }), ct);
            throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can record a broken or missing part.");
        }

        var site = await FoodPack.SiteOfAsync(db, asset.LocationId, ct) ?? throw new NotFoundException("Asset");
        if (!(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.PackRecords, Actions.Create, site)) throw new NotFoundException("Asset");
        if (req.SiteId is { } named && named != site) throw new ValidationException("siteId", "The asset is at another site.");
        if (!await switches.IsActiveAsync(FoodPack.Code, site, ct)) throw new NotFoundException("Asset"); // the pack off at the site: the unknown-id answer

        var errors = new Dictionary<string, string[]>();
        var part = Clean(req.Part);
        if (part is not { Length: >= PartMin and <= PartMax }) errors["part"] = [$"Name the part in {PartMin} to {PartMax} characters."];
        var kind = Clean(req.Kind);
        if (kind is null || !Kinds.Contains(kind)) errors["kind"] = ["Choose broken or missing."];
        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) errors["note"] = [$"Keep the note to {NoteMax} characters."];
        var key = Clean(req.ClientRecordKey);
        if (key is { Length: > KeyMax }) errors["clientRecordKey"] = [$"Keep the record key to {KeyMax} characters."];
        if (errors.Count > 0) throw new ValidationException(errors);

        if ((await FoodPack.LiveFlagsAsync(db, asset.Id, FoodPack.FoodFlags, ct)).Count == 0)
            throw new CodedException(422, "food_flag_required", "Record a broken or missing part on an asset marked as a food-contact surface or in a food area.",
                new Dictionary<string, object?> { ["field"] = "assetId" });

        string? orderNumber = null;
        if (req.WorkOrderId is { } woId)
        {
            orderNumber = await db.Set<WorkOrder>().AsNoTracking().Where(w => w.Id == woId && w.SiteId == site).Select(w => w.Number).SingleOrDefaultAsync(ct)
                          ?? throw new NotFoundException("Work order");
        }

        var packId = await db.Set<Pack>().AsNoTracking().Where(p => p.Code == FoodPack.Code).Select(p => p.Id).SingleAsync(ct);
        await activity.EnsureActiveAsync(packId, site, ct); // a switch-off at the same moment is waited for, then refused
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["part"] = part, ["kind"] = kind, ["work_order_ref"] = orderNumber, ["note"] = note,
            ["occurred_at"] = req.OccurredAt is { } at ? at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) : null,
        };
        var made = await keyed.GetOrCreateAsync(new KeyedPackRecordRequest(FoodPack.BrokenPartType, site, asset.Id, Trim("Broken or missing part: " + part, 200), fields,
            key ?? FoodPack.BrokenPartType + ":" + Ids.New().ToString("N")), ct);
        if (made.Created)
        {
            if (req.WorkOrderId is { } linked) await keyed.LinkAsync(made.Id, "work_order", linked, null, ct);
            var data = new Dictionary<string, string>
            {
                ["asset"] = asset.Tag, ["part"] = part!, ["kind"] = kind!, ["work_order"] = orderNumber ?? string.Empty, ["link"] = $"/pack-records/{made.Id}",
            };
            var sent = await audience.SendAsync(FoodPack.BrokenPartNotice, site, data, "pack_record", made.Id, $"brokenpart:{made.Id:N}", null, ct);
            await audit.WriteAsync(new AuditEntry(FoodEvents.BrokenPartRecorded, "pack_record", made.Id, null,
                new { record_type = FoodPack.BrokenPartType, asset_id = asset.Id, kind, work_order_id = req.WorkOrderId, source_ref = key, audience_count = sent.Count, fallback = sent.Fallback },
                null, SiteId: site), ct);
        }

        var available = await db.Set<RecordType>().AsNoTracking().AnyAsync(t => t.Code == FoodPack.CorrectiveActionType, ct);
        var view = await ViewAsync(made.Id, ct) ?? throw new NotFoundException("Record");
        return (view with { Offers = [new FoodOffer(FoodPack.CorrectiveActionOffer, true, available)] }, made.Created);
    }

    /// <summary>The broken-part records at the caller's pack_records.view sites (newest first, at most 500); records stay readable after a switch-off.</summary>
    public async Task<IReadOnlyList<BrokenPartView>> ListAsync(Guid? siteId, CancellationToken ct = default)
    {
        var sites = await ViewSitesAsync(ct);
        var q = from r in db.Set<PackRecord>().AsNoTracking()
                join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                where t.Code == FoodPack.BrokenPartType
                select r;
        if (sites is not null) q = q.Where(r => sites.Contains(r.SiteId));
        if (siteId is { } s) q = q.Where(r => r.SiteId == s);
        var ids = await q.OrderByDescending(r => r.CreatedAt).Select(r => r.Id).Take(500).ToListAsync(ct);
        var list = new List<BrokenPartView>();
        foreach (var id in ids)
            if (await ViewAsync(id, ct) is { } v) list.Add(v);
        return list;
    }

    /// <summary>One record; another organization's, a site the caller cannot view or another record type: the unknown-id 404.</summary>
    public async Task<BrokenPartView> GetAsync(Guid id, CancellationToken ct = default)
    {
        var v = await ViewAsync(id, ct) ?? throw new NotFoundException("Record");
        var sites = await ViewSitesAsync(ct);
        if (sites is not null && !sites.Contains(v.SiteId)) throw new NotFoundException("Record");
        return v;
    }

    private async Task<List<Guid>?> ViewSitesAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        if (await FoodPack.IsExternalAsync(db, actor, ct)) return [];
        var set = (await access.ForUserAsync(actor.ActorId, null, ct)).SitesFor($"{Areas.PackRecords}.{Actions.View}");
        if (set is null) return [];
        return set.AllSites ? null : [.. set.SiteIds];
    }

    private async Task<BrokenPartView?> ViewAsync(Guid id, CancellationToken ct)
    {
        var row = await (from r in db.Set<PackRecord>().AsNoTracking()
                         join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                         where r.Id == id && t.Code == FoodPack.BrokenPartType
                         select r).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var f = await PackRecordVehicles.EffectiveFieldsAsync(db, row.Id, row.Fields, ct);
        var tag = row.AssetId is { } a ? await db.Set<Asset>().AsNoTracking().Where(x => x.Id == a).Select(x => x.Tag).SingleOrDefaultAsync(ct) : null;
        var order = await db.Set<PackRecordLink>().AsNoTracking().Where(l => l.PackRecordId == row.Id && l.LinkKind == "work_order" && l.EndedAt == null)
            .Select(l => (Guid?)l.TargetId).FirstOrDefaultAsync(ct);
        return new BrokenPartView(row.Id, FoodPack.BrokenPartType, row.SiteId, row.AssetId, tag, f.GetValueOrDefault("part") ?? string.Empty, f.GetValueOrDefault("kind") ?? string.Empty,
            row.Status, order, f.GetValueOrDefault("note"), row.OccurredAt, row.SourceRef, row.CreatedAt, row.CreatedBy);
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];
}
