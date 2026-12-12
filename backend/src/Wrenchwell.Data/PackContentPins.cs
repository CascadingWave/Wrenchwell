using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 12 Gate 4 (CSE-17; F523 "the version in force"): the pack content a switch-on materializes. The switch-on pins the content version in force
/// at its scope (app.pack_switch.content_version_id, written before the observers run in the same unit of work); every switch-on materializer
/// (config lists, visibility rules, permit drafts, checklist and clock templates, PM definitions, qualification requirements, reporting, packet
/// items, asset classes, signature levels) reads that pinned version, never a later version whose effective date has not come. A switch-on
/// without a pin (no version in force yet at its scope) keeps the earlier rule: the latest version by effective date.
/// </summary>
public static class PackContentPins
{
    /// <summary>
    /// Review fix (FX4-1): the content IN FORCE for a read at a site: the version the site's own live switch row pins, else the version the
    /// organization's live switch row pins, and only when neither pins one the newest loaded version. (<see cref="SwitchedOn"/> answers what a
    /// switch-on at a scope materialises, so for a site with no pin row it lists every version; it is not the in-force read.)
    /// </summary>
    public static async Task<string?> InForceContentAsync(AppDbContext db, Guid packId, Guid? siteId, CancellationToken ct = default, DateTimeOffset? now = null,
        bool earliestWhenNoneEffective = false) =>
        (await InForceVersionAsync(db, packId, siteId, ct, now, earliestWhenNoneEffective))?.Content;

    /// <summary>The version in force (its id and content), by the same cascade as <see cref="InForceContentAsync"/> (review nit: the id is chosen, never matched by content text).</summary>
    public static async Task<(Guid Id, string? Content)?> InForceVersionAsync(AppDbContext db, Guid packId, Guid? siteId, CancellationToken ct = default, DateTimeOffset? now = null,
        bool earliestWhenNoneEffective = false)
    {
        ArgumentNullException.ThrowIfNull(db);
        var pins = await db.Set<PackSwitch>().AsNoTracking()
            .Where(s => s.PackId == packId && (s.SiteId == siteId || s.SiteId == null) && s.State == "on" && s.EffectiveTo == null && s.ContentVersionId != null)
            .Select(s => new { s.SiteId, s.ContentVersionId }).ToListAsync(ct);
        var pin = (siteId is not null ? pins.FirstOrDefault(p => p.SiteId == siteId) : null) ?? pins.FirstOrDefault(p => p.SiteId == null);
        var versions = db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId && v.Content != null);
        if (pin?.ContentVersionId is { } pinned) return await versions.Where(v => v.Id == pinned).Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct) is { } hit1 ? (hit1.Id, hit1.Content) : null;
        // Gate 4 fix (CSE-4): with no pin, the newest version already EFFECTIVE on the site's local date (never a future-dated, unadopted one).
        // The instant is the caller's request clock when it passes one, else the wall clock (the production clock).
        var instant = now ?? DateTimeOffset.UtcNow;
        var today = siteId is { } site ? await R5Reads.LocalDateAsync(db, site, instant, ct) : DateOnly.FromDateTime(instant.UtcDateTime);
        // review fix (G4 r2): none effective yet answers none (a future version never reads as in force), except for a caller that must fail
        // closed (the retire guards: earliestWhenNoneEffective), which gets the earliest loaded version. The fallback query runs only then.
        var top = await versions.Where(v => v.EffectiveFrom <= today).OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt)
            .Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct);
        if (top is not null) return (top.Id, top.Content);
        if (!earliestWhenNoneEffective) return null;
        var first = await versions.OrderBy(v => v.EffectiveFrom).ThenBy(v => v.CreatedAt).Select(v => new { v.Id, v.Content }).FirstOrDefaultAsync(ct);
        return first is null ? null : (first.Id, first.Content);
    }

    /// <summary>The content versions of the pack a switch-on at <paramref name="siteId"/> (null = the organization) materializes, newest first.</summary>
    public static IQueryable<PackContentVersion> SwitchedOn(AppDbContext db, Guid packId, Guid? siteId)
    {
        ArgumentNullException.ThrowIfNull(db);
        var pinned = db.Set<PackSwitch>().AsNoTracking()
            .Where(s => s.PackId == packId && s.SiteId == siteId && s.State == "on" && s.EffectiveTo == null && s.ContentVersionId != null)
            .Select(s => s.ContentVersionId!.Value);
        return db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId && v.Content != null && (!pinned.Any() || pinned.Contains(v.Id)))
            .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt);
    }
}
