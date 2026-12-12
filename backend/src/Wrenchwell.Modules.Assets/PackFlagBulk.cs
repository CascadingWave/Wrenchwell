using Microsoft.EntityFrameworkCore;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Assets.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Assets;

/// <summary>
/// POST /assets/pack-flags/bulk (Run 13b R3, HCF-33): set or clear one pack flag on many assets, by ids or by a filter, with a reason. Run 15 G4
/// (CR1-6): an item's outcome is set | cleared | unchanged | refused | not_found; counts.set counts the changes (set or cleared).
/// </summary>
public sealed record BulkPackFlagFilter(Guid? SiteId, Guid? ClassId, Guid? LocationId);

public sealed record BulkPackFlagRequest(string? FlagCode, bool? Set, IReadOnlyList<Guid>? AssetIds, BulkPackFlagFilter? Filter, string? Reason);

public sealed record BulkPackFlagItem(Guid AssetId, string Outcome, string? Code = null);

public sealed record BulkPackFlagCounts(int Set, int Unchanged, int Refused, int NotFound);

public sealed record BulkPackFlagResult(IReadOnlyList<BulkPackFlagItem> Items, BulkPackFlagCounts Counts);

/// <summary>
/// Run 13b R3 (HR18, HCF-33): a person sets or clears one pack flag on up to 200 assets in one act. Each asset goes through the single flag path
/// (the same checks, audit row and data-quality effect, one asset.pack_flag_set or asset.pack_flag_cleared per asset changed) inside its own
/// savepoint, so one refused asset never undoes the others; a foreign or unseen asset reads not_found exactly like an unknown id. A non-person
/// caller is refused 403 regulated_action_person_only with ONE refusal row before anything is read. One assets.packflag.bulk row names the
/// counts and the reason. Replay of an operation id is the route's (the first answer, nothing written again).
/// </summary>
public sealed class PackFlagBulk(AppDbContext db, AssetService assets, IActorContext actor, IAuditWriter audit, IRefusalAudit refusals, AssetAccess access)
{
    public const int MaxAssets = 200;
    public const string BulkEvent = "assets.packflag.bulk";
    private const string Savepoint = "pack_flag_bulk";

    public async Task<BulkPackFlagResult> BulkSetAsync(BulkPackFlagRequest req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(AssetR4Events.PackFlagRefused, AssetService.RecordType, Ids.New(), null,
                new { flag = req.FlagCode?.Trim(), action = "bulk", actor_kind = ActorKinds.ToDb(actor.ActorKind), source = actor.Source, code = RegulatedActorGuard.Code }, null), ct);
            throw new CodedException(403, RegulatedActorGuard.Code, RegulatedActorGuard.Message);
        }

        var errors = new Dictionary<string, string[]>();
        var code = req.FlagCode?.Trim();
        if (string.IsNullOrEmpty(code)) errors["flagCode"] = ["Choose the flag."];
        if (req.Set is null) errors["set"] = ["Say whether the flag is set or cleared."];
        var reason = req.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 1000) errors["reason"] = ["Say why, in 3 to 1000 characters."];
        if (req.AssetIds is { Count: > MaxAssets }) errors["assetIds"] = [$"Send at most {MaxAssets} assets at a time."];
        if (req.AssetIds is not { Count: > 0 } && req.Filter is null) errors["assetIds"] = ["Choose the assets, or a filter."];
        if (req.AssetIds is { Count: > 0 } && req.Filter is not null) errors["filter"] = ["Send the assets or a filter, not both."]; // review fix (FX3-5): never a silently ignored filter
        if (errors.Count > 0) throw new ValidationException(errors);

        var ids = req.AssetIds is { Count: > 0 } given ? [.. given.Distinct()] : await FilteredAsync(req.Filter!, ct);
        if (ids.Count > MaxAssets) throw new ValidationException("assetIds", $"The filter matches more than {MaxAssets} assets: narrow it.");
        var items = new List<BulkPackFlagItem>();
        foreach (var id in ids) items.Add(await OneAsync(id, code!, req.Set!.Value, reason!, ct));
        // Run 15 G4 (CR1-6): counts.set counts every change, set or cleared (the screen reads it as "{set} changed")
        var counts = new BulkPackFlagCounts(items.Count(i => i.Outcome is "set" or "cleared"), items.Count(i => i.Outcome == "unchanged"), items.Count(i => i.Outcome == "refused"),
            items.Count(i => i.Outcome == "not_found"));
        await audit.WriteAsync(new AuditEntry(BulkEvent, AssetService.RecordType, Ids.New(), null, // the entity id is the batch id
            new { flag = code, set = req.Set, counts = new { set = counts.Set, unchanged = counts.Unchanged, refused = counts.Refused, not_found = counts.NotFound }, assets = items.Count },
            reason), ct);
        return new BulkPackFlagResult(items, counts);
    }

    private async Task<BulkPackFlagItem> OneAsync(Guid id, string code, bool set, string reason, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (tx is not null) await tx.CreateSavepointAsync(Savepoint, ct);
        try
        {
            if (set) await assets.SetPackFlagAsync(id, new SetPackFlag(code, reason), ct);
            else await assets.ClearPackFlagAsync(id, code, new ClearPackFlag(reason), ct); // Run 15 R5 (FDA-05): the batch reason is the clear note
            if (tx is not null) await tx.ReleaseSavepointAsync(Savepoint, ct);
            return new BulkPackFlagItem(id, set ? "set" : "cleared"); // Run 15 G4 (CR1-6): a clear reports cleared, never set
        }
        catch (Exception e) when (e is NotFoundException or ConflictException or CodedException or ValidationException or ForbiddenException)
        {
            if (tx is not null) await tx.RollbackToSavepointAsync(Savepoint, CancellationToken.None);
            db.ChangeTracker.Clear();
            return e switch
            {
                NotFoundException => new BulkPackFlagItem(id, "not_found"),
                ConflictException c when c.Extensions is { } x && x.TryGetValue("state", out var st) && st as string == "unchanged" => new BulkPackFlagItem(id, "unchanged"),
                CodedException c => new BulkPackFlagItem(id, "refused", c.Code),
                ValidationException => new BulkPackFlagItem(id, "refused", "validation"),
                ForbiddenException => new BulkPackFlagItem(id, "refused", "forbidden"),
                _ => new BulkPackFlagItem(id, "refused", "conflict"),
            };
        }
    }

    /// <summary>The live assets the filter matches (site, class, location subtree), read under the caller's visibility (RLS), at most one more than the cap.</summary>
    private async Task<List<Guid>> FilteredAsync(BulkPackFlagFilter f, CancellationToken ct)
    {
        var q = db.Set<Asset>().AsNoTracking().Where(a => a.Status != AssetStatuses.Retired && a.Status != AssetStatuses.Disposed);
        if (f.ClassId is { } cls) q = q.Where(a => a.AssetClassId == cls);
        if (f.LocationId is { } loc) q = q.Where(a => db.Set<LocationClosure>().Any(c => c.AncestorId == loc && c.DescendantId == a.LocationId));
        if (f.SiteId is { } site) q = q.Where(a => db.Set<LocationClosure>().Any(c => c.AncestorId == site && c.DescendantId == a.LocationId));
        // Gate 4 fix (CSE-8, RS): a filter matches only assets at the sites the caller may see (assets.view) BEFORE the cap, so a site-limited
        // caller never learns another site's asset ids (explicit ids keep their not_found answer)
        if (await access.SitesAsync(Areas.Assets, Actions.View, ct) is { } mine)
        {
            var seen = mine.ToList();
            q = q.Where(a => db.Set<LocationClosure>().Any(c => seen.Contains(c.AncestorId) && c.DescendantId == a.LocationId));
        }

        return await q.OrderBy(a => a.TagNormalized).Select(a => a.Id).Take(MaxAssets + 1).ToListAsync(ct);
    }
}
