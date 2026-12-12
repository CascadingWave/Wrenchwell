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
/// Run 9 R6 changing coupling between assets (PEN-41, PK7, D19; contract R6Support T2). A coupling is an effective-dated link of two assets
/// (a tractor and a trailer): it never writes parent_asset_id and never moves either asset. The pair is stored once (lower id first); the
/// periods of one pair never overlap (the database is the arbiter: ctrg_asset_coupling_no_overlap, 23P01, answered 409 coupling_overlap); an
/// asset may have several partners at once. Starting needs assets.edit at the asset's site and at the partner's site (a partner the caller
/// cannot edit is the unknown-asset 404); a retired or disposed asset is never coupled; the start is a site date not later than the asset's site
/// today. Every change is audited in its transaction (assets.coupling.started, .ended, .corrected with old and new values). A person holding an
/// external account (sign-only or external read) reads and writes no couplings (the R3/R4/R5 S1 scoping, K704).
/// </summary>
public sealed class AssetCouplingService(AppDbContext db, AssetService assets, AssetAccess access, IActorContext actor, IAuditWriter audit, IClock clock)
{
    private const string AssetEntity = "Asset";
    private const string Entity = "Coupling";
    private const int NoteMax = 500;
    private const int ReasonMax = 1000;

    private bool IsPerson => actor.ActorKind == ActorKind.User;

    /// <summary>GET /assets/{id}/couplings: every coupling of the asset (either side of the pair) whose partner the caller can see, newest first.</summary>
    public async Task<IReadOnlyList<CouplingView>> ListAsync(Guid assetId, CancellationToken ct = default)
    {
        var (asset, _) = await VisibleAsync(assetId, ct);
        var rows = await db.Set<AssetCoupling>().AsNoTracking().Where(c => c.AssetLoId == asset.Id || c.AssetHiId == asset.Id)
            .OrderByDescending(c => c.StartedOn).ThenByDescending(c => c.Id).ToListAsync(ct);
        return await ViewsAsync(asset.Id, rows, ct);
    }

    /// <summary>
    /// Run 13 R1 (FL2, FLT-14 AC2): the units coupled to the asset on a site-local date (each period with started_on on or before it and no
    /// end or an end on or after it). changeoverDay is true on a date where one coupling ends and another starts.
    /// </summary>
    public async Task<CouplingsOnView> OnAsync(Guid assetId, DateOnly on, CancellationToken ct = default)
    {
        var (asset, _) = await VisibleAsync(assetId, ct);
        var rows = await db.Set<AssetCoupling>().AsNoTracking().Where(c => (c.AssetLoId == asset.Id || c.AssetHiId == asset.Id) && c.StartedOn <= on && (c.EndedOn == null || c.EndedOn >= on))
            .OrderBy(c => c.StartedOn).ThenBy(c => c.Id).ToListAsync(ct);
        var views = await ViewsAsync(asset.Id, rows, ct);
        var changeover = views.Any(v => v.EndedOn == on) && views.Any(v => v.StartedOn == on);
        return new CouplingsOnView(on, [.. views.Select(v => new CoupledUnit(v.PartnerAssetId, v.PartnerTag, v.CouplingKindValueId, v.StartedOn, v.EndedOn,
            changeover && (v.EndedOn == on || v.StartedOn == on)))]);
    }

    /// <summary>POST /assets/{id}/couplings (PEN-41-AC1 to AC3, AC6).</summary>
    public async Task<CouplingView> StartAsync(Guid assetId, StartCoupling req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        Asset asset;
        Guid site;
        try
        {
            (asset, site) = await EditableAsync(assetId, ct);
        }
        catch (NotFoundException)
        {
            // Run 14 R5 (REF-50-AC5, Developer convention): a same-organization person who may change assets at the partner's site, but not at this
            // asset's site, is refused 403 (an in-scope person without the verb there); another organization's id and a caller with no edit
            // grant at either asset's site keep the unknown-id 404 (RLS hides the row; no oracle beyond the caller's own editable partner)
            if (req.PartnerAssetId is { } named && await OutOfSiteOfEditorAsync(assetId, named, ct))
                throw new ForbiddenException("You do not have permission to change assets at this asset's site.");
            throw;
        }

        if (req.PartnerAssetId is not { } partnerId) throw new ValidationException("partnerAssetId", "Choose the asset to couple with.");
        if (req.StartedOn is not { } started) throw new ValidationException("startedOn", "Enter the date the coupling started.");
        if (partnerId == asset.Id) throw new CodedException(422, AssetR6Codes.CouplingSelf, AssetR6Codes.SelfText);
        var (partner, _) = await PartnerAsync(partnerId, ct);
        if (!AssetStatuses.IsLive(asset.Status) || !AssetStatuses.IsLive(partner.Status)) throw new CodedException(422, AssetR6Codes.NotCouplable, AssetR6Codes.NotCouplableText);
        if (req.EndedOn is { } end && end < started) throw new CodedException(422, AssetR6Codes.RangeInvalid, AssetR6Codes.RangeText);
        await EnsureNotFutureAsync(site, started, ct);
        var note = Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        // Run 13 R1 (FLT-14 AC5): a coupling kind comes from a coupling-kind list (a list whose code ends in coupling_kinds, such as a pack list)
        if (req.CouplingKindValueId is { } kind && !await (from v in db.Set<ConfigListValue>().AsNoTracking()
                                                            join l in db.Set<ConfigList>().AsNoTracking() on v.ListId equals l.Id
                                                            where v.Id == kind && v.Active && l.Code != null && l.Code.EndsWith("coupling_kinds")
                                                            select v.Id).AnyAsync(ct))
            throw new ValidationException("couplingKindValueId", "Choose a coupling kind from the list.");
        var (lo, hi) = Pair(asset.Id, partner.Id);
        if (await OverlapStartAsync(lo, hi, started, req.EndedOn, null, ct) is { } from) throw new CodedException(409, AssetR6Codes.CouplingOverlap, AssetR6Codes.OverlapText(from));

        var row = new AssetCoupling { Id = Ids.New(), AssetLoId = lo, AssetHiId = hi, StartedOn = started, EndedOn = req.EndedOn, CouplingKindValueId = req.CouplingKindValueId, Note = note };
        db.Add(row);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR6Events.CouplingStarted, AssetR6EntityTypes.Coupling, row.Id, null, new
        {
            asset_id = asset.Id, partner_asset_id = partner.Id, asset_lo_id = lo, asset_hi_id = hi, asset_tag = asset.Tag, partner_tag = partner.Tag,
            started_on = row.StartedOn, ended_on = row.EndedOn, coupling_kind_value_id = row.CouplingKindValueId, note,
        }, SiteId: site), ct);
        return (await ViewsAsync(asset.Id, [row], ct))[0];
    }

    /// <summary>PUT /assets/{id}/couplings/{couplingId}/end (PEN-41-AC5): the last day of an open coupling (not before its start).</summary>
    public async Task<CouplingView> EndAsync(Guid assetId, Guid couplingId, EndCoupling req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, site) = await EditableAsync(assetId, ct);
        var row = await OfAssetAsync(asset.Id, couplingId, ct);
        if (req.EndedOn is not { } end) throw new ValidationException("endedOn", "Enter the last day of the coupling.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != row.RowVersion) throw new ConcurrencyException((await ViewsAsync(asset.Id, [row], ct))[0]);
        if (row.EndedOn is not null) throw new ConflictException("This coupling has already ended. Correct it with a reason instead.");
        if (end < row.StartedOn) throw new CodedException(422, AssetR6Codes.RangeInvalid, AssetR6Codes.RangeText);
        var reason = Clean(req.Reason);
        if (reason is { Length: > ReasonMax }) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        row.EndedOn = end;
        row.EndedBy = IsPerson ? actor.ActorId : null;
        row.EndReason = reason;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR6Events.CouplingEnded, AssetR6EntityTypes.Coupling, row.Id, new { ended_on = (DateOnly?)null },
            new { asset_lo_id = row.AssetLoId, asset_hi_id = row.AssetHiId, started_on = row.StartedOn, ended_on = row.EndedOn, reason }, reason, SiteId: site), ct);
        return (await ViewsAsync(asset.Id, [row], ct))[0];
    }

    /// <summary>PUT /assets/{id}/couplings/{couplingId} (PEN-41-AC5): a correction of the dates or the note; the reason is required and audited.</summary>
    public async Task<CouplingView> CorrectAsync(Guid assetId, Guid couplingId, CorrectCoupling req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var (asset, site) = await EditableAsync(assetId, ct);
        var row = await OfAssetAsync(asset.Id, couplingId, ct);
        var reason = Clean(req.Reason);
        if (reason is null) throw new CodedException(422, AssetR6Codes.ReasonRequired, AssetR6Codes.ReasonText);
        if (reason.Length > ReasonMax) throw new ValidationException("reason", $"Keep the reason to {ReasonMax} characters.");
        if (req.RowVersion is not { } rv) throw new ValidationException("rowVersion", "The row version is required.");
        if (rv != row.RowVersion) throw new ConcurrencyException((await ViewsAsync(asset.Id, [row], ct))[0]);
        var started = req.StartedOn ?? row.StartedOn;
        // Run 9 R6-FIX (R6-4, F4): an omitted endedOn keeps the stored end (and its reason); only the explicit clearEnd reopens
        if (req.ClearEnd == true && req.EndedOn is not null) throw new ValidationException("clearEnd", "Either give the end date or reopen the coupling, not both.");
        var ended = req.ClearEnd == true ? null : req.EndedOn ?? row.EndedOn;
        if (ended is { } e && e < started) throw new CodedException(422, AssetR6Codes.RangeInvalid, AssetR6Codes.RangeText);
        await EnsureNotFutureAsync(site, started, ct);
        var note = req.Note is null ? row.Note : Clean(req.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");
        if (await OverlapStartAsync(row.AssetLoId, row.AssetHiId, started, ended, row.Id, ct) is { } from)
            throw new CodedException(409, AssetR6Codes.CouplingOverlap, AssetR6Codes.OverlapText(from));
        var old = new { started_on = row.StartedOn, ended_on = row.EndedOn, note = row.Note };
        if (old.started_on == started && old.ended_on == ended && old.note == note) return (await ViewsAsync(asset.Id, [row], ct))[0];
        row.StartedOn = started;
        row.EndedOn = ended;
        row.Note = note;
        if (ended is null)
        {
            row.EndedBy = null;
            row.EndReason = null;
        }

        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(AssetR6Events.CouplingCorrected, AssetR6EntityTypes.Coupling, row.Id, old,
            new { asset_lo_id = row.AssetLoId, asset_hi_id = row.AssetHiId, started_on = row.StartedOn, ended_on = row.EndedOn, note = row.Note, reason }, reason, SiteId: site), ct);
        return (await ViewsAsync(asset.Id, [row], ct))[0];
    }

    /// <summary>
    /// The couplings of <paramref name="assetId"/> for the coupled timeline (K5 A8): partner, partner tag and period, for partners the caller
    /// can see; none for an external account.
    /// </summary>
    public async Task<IReadOnlyList<(Guid Partner, string PartnerTag, DateOnly From, DateOnly? To)>> PeriodsAsync(Guid assetId, CancellationToken ct = default)
    {
        if (await ExternalAsync(ct)) return [];
        var rows = await db.Set<AssetCoupling>().AsNoTracking().Where(c => c.AssetLoId == assetId || c.AssetHiId == assetId).ToListAsync(ct);
        var views = await ViewsAsync(assetId, rows, ct);
        return [.. views.Select(v => (v.PartnerAssetId, v.PartnerTag, v.StartedOn, v.EndedOn))];
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The pair's lower and higher id as PostgreSQL orders uuid (the text form, byte order).</summary>
    public static (Guid Lo, Guid Hi) Pair(Guid a, Guid b) => string.CompareOrdinal(a.ToString("D"), b.ToString("D")) < 0 ? (a, b) : (b, a);

    private async Task<DateOnly?> OverlapStartAsync(Guid lo, Guid hi, DateOnly from, DateOnly? to, Guid? except, CancellationToken ct)
    {
        var others = await db.Set<AssetCoupling>().AsNoTracking().Where(c => c.AssetLoId == lo && c.AssetHiId == hi && c.Id != except).ToListAsync(ct);
        var hit = others.Where(c => (c.EndedOn is null || c.EndedOn >= from) && (to is null || c.StartedOn <= to)).OrderBy(c => c.StartedOn).FirstOrDefault();
        return hit?.StartedOn;
    }

    private async Task EnsureNotFutureAsync(Guid site, DateOnly started, CancellationToken ct)
    {
        var today = await R5Reads.LocalDateAsync(db, site, clock.UtcNow, ct);
        if (started > today) throw new CodedException(422, AssetR6Codes.StartInFuture, AssetR6Codes.FutureText);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ExclusionViolation })
        {
            // PEN-41-AC6: a concurrent start of the same pair won the advisory lock; the transaction is aborted, so the text names no date
            throw new CodedException(409, AssetR6Codes.CouplingOverlap, AssetR6Codes.ConcurrentOverlapText);
        }
    }

    private async Task<(Asset Asset, Guid Site)> VisibleAsync(Guid assetId, CancellationToken ct)
    {
        if (await ExternalAsync(ct)) throw new NotFoundException(AssetEntity);
        var (asset, loc) = await assets.LoadAsync(assetId, ct);
        return (asset, loc.SiteId);
    }

    /// <summary>Run 14 R5: the asset exists in the organization (under RLS) and the caller may view and edit assets at the named partner's site.</summary>
    private async Task<bool> OutOfSiteOfEditorAsync(Guid assetId, Guid partnerId, CancellationToken ct)
    {
        if (await ExternalAsync(ct) || !await db.Set<Asset>().AsNoTracking().AnyAsync(a => a.Id == assetId, ct)) return false;
        try
        {
            _ = await PartnerAsync(partnerId, ct);
            return true;
        }
        catch (NotFoundException)
        {
            return false;
        }
    }

    private async Task<(Asset Asset, Guid Site)> EditableAsync(Guid assetId, CancellationToken ct)
    {
        var (asset, site) = await VisibleAsync(assetId, ct);
        await access.EnsureAsync(Areas.Assets, Actions.Edit, site, "You do not have permission to change assets at this site.", ct);
        return (asset, site);
    }

    /// <summary>The partner when the caller may edit assets at its site; an unknown, hidden or not editable partner is the unknown-asset 404 (no oracle).</summary>
    private async Task<(Asset Asset, Guid Site)> PartnerAsync(Guid partnerId, CancellationToken ct)
    {
        var partner = await db.Set<Asset>().AsNoTracking().SingleOrDefaultAsync(a => a.Id == partnerId, ct) ?? throw new NotFoundException(AssetEntity);
        var site = await R5Reads.SiteOfLocationAsync(db, partner.LocationId, ct) ?? throw new NotFoundException(AssetEntity);
        if (!await access.HasForSiteAsync(Areas.Assets, Actions.View, site, ct) || !await access.HasForSiteAsync(Areas.Assets, Actions.Edit, site, ct))
            throw new NotFoundException(AssetEntity);
        return (partner, site);
    }

    private async Task<AssetCoupling> OfAssetAsync(Guid assetId, Guid couplingId, CancellationToken ct)
    {
        var row = await db.Set<AssetCoupling>().SingleOrDefaultAsync(c => c.Id == couplingId && (c.AssetLoId == assetId || c.AssetHiId == assetId), ct)
                  ?? throw new NotFoundException(Entity);
        var partner = row.AssetLoId == assetId ? row.AssetHiId : row.AssetLoId;
        var partnerSite = await R5Reads.SiteOfAssetAsync(db, partner, ct);
        if (partnerSite is not { } ps || !await access.HasForSiteAsync(Areas.Assets, Actions.View, ps, ct)) throw new NotFoundException(Entity);
        return row;
    }

    private async Task<List<CouplingView>> ViewsAsync(Guid assetId, IReadOnlyList<AssetCoupling> rows, CancellationToken ct)
    {
        var partnerIds = rows.Select(r => r.AssetLoId == assetId ? r.AssetHiId : r.AssetLoId).Distinct().ToList();
        var partners = await db.Set<Asset>().AsNoTracking().Where(a => partnerIds.Contains(a.Id)).Select(a => new { a.Id, a.Tag, a.Name, a.LocationId }).ToListAsync(ct);
        var sites = await access.SitesAsync(Areas.Assets, Actions.View, ct);
        var visible = new Dictionary<Guid, (string Tag, string Name)>();
        foreach (var p in partners)
        {
            if (sites is not null)
            {
                var site = await R5Reads.SiteOfLocationAsync(db, p.LocationId, ct);
                if (site is not { } s || !sites.Contains(s)) continue;
            }

            visible[p.Id] = (p.Tag, p.Name);
        }

        return [.. rows.Select(r => (Row: r, Partner: r.AssetLoId == assetId ? r.AssetHiId : r.AssetLoId))
            .Where(x => visible.ContainsKey(x.Partner))
            .Select(x => new CouplingView(x.Row.Id, assetId, x.Partner, visible[x.Partner].Tag, visible[x.Partner].Name, x.Row.StartedOn, x.Row.EndedOn,
                x.Row.CouplingKindValueId, x.Row.Note, x.Row.EndReason, x.Row.EndedOn is null, x.Row.RowVersion))];
    }

    private async Task<bool> ExternalAsync(CancellationToken ct) =>
        IsPerson && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
