using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 12 R3 (RPT-06-AC6 kept, S25, F508): the report codes the content of the packs on for the organization (or one of its sites) declares
/// (manifest report_definitions). The Reporting module asks this, so it never reads a pack switch itself (D2: no tier or switch gating in
/// Reporting); the behaviour is the R2c one moved here unchanged.
/// </summary>
/// <remarks>Run 12 R6 (SAF-70, D12): the same versions serve <see cref="IPackContentInForce"/> (one read per request).</remarks>
public sealed class DeclaredReports(AppDbContext db, IClock clock) : IDeclaredReports, IPackContentInForce
{
    private IReadOnlySet<string>? _codes;
    private IReadOnlyList<PackContentInForceItem>? _all;

    /// <summary>
    /// Run 12 RF D (fixitems_r3 item 7): only the content version in effect for each switch on is read (the version stamped on the switch at
    /// switch-on, else the pack's latest content version), never every historical version; the answer is cached for the request (scoped).
    /// Review fix cluster F (fixitems_r3b 1): the fallback of an unpinned (legacy) switch is the latest version IN FORCE, effective on or before
    /// the site-local today of the switch's site (the organization's business date for an organization switch), as
    /// PackSwitchService.ContentInForceAsync, never a future-dated version.
    /// </summary>
    public async Task<IReadOnlySet<string>> CodesAsync(CancellationToken ct = default) => _codes ??= await LoadAsync(ct);

    /// <summary>One item per pack on (the newest of its in-force versions when its switches pin different ones), ordered by pack code.</summary>
    public async Task<IReadOnlyList<PackContentInForceItem>> ContentsAsync(CancellationToken ct = default) =>
    [
        .. (await AllAsync(ct)).GroupBy(c => c.PackId).Select(g => g.First()).OrderBy(c => c.PackCode, StringComparer.Ordinal),
    ];

    public async Task<IReadOnlyList<PackContentInForceItem>> ContentsAtSiteAsync(Guid siteId, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.EffectiveTo == null && (x.SiteId == siteId || x.SiteId == null))
            .Select(x => new { x.PackId, x.SiteId, x.State }).ToListAsync(ct);
        var result = new List<PackContentInForceItem>();
        foreach (var g in rows.GroupBy(x => x.PackId))
        {
            var site = g.FirstOrDefault(x => x.SiteId == siteId)?.State;
            var org = g.FirstOrDefault(x => x.SiteId == null)?.State;
            if (!PackSwitchService.Effective(org, site)) continue;
            var pack = await db.Set<Pack>().AsNoTracking().Where(p => p.Id == g.Key).Select(p => new { p.Id, p.Code }).SingleOrDefaultAsync(ct);
            if (pack is null) continue;
            if (await PackContentPins.InForceVersionAsync(db, pack.Id, siteId, ct, now) is not { Content: { } content } version) continue;
            result.Add(new PackContentInForceItem(pack.Id, pack.Code, version.Id, content));
        }

        return [.. result.OrderBy(c => c.PackCode, StringComparer.Ordinal)];
    }

    /// <summary>Every in-force content version of the packs on, newest first within a pack (read once per request).</summary>
    private async Task<IReadOnlyList<PackContentInForceItem>> AllAsync(CancellationToken ct) => _all ??= await LoadContentsAsync(ct);

    /// <summary>Run 13 R3 (FLT-18, FLT-40): the declared definitions with their source and the sites their pack is on at (null: the organization switch).</summary>
    public async Task<IReadOnlyList<DeclaredReport>> DefinitionsAsync(CancellationToken ct = default)
    {
        var on = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.EffectiveTo == null && x.State == "on").Select(x => new { x.PackId, x.SiteId }).ToListAsync(ct);
        var result = new List<DeclaredReport>();
        foreach (var c in await ContentsAsync(ct))
        {
            if (JsonNode.Parse(c.Content) is not JsonObject o || o["report_definitions"] is not JsonArray items) continue;
            var switches = on.Where(x => x.PackId == c.PackId).ToList();
            IReadOnlySet<Guid>? sites = switches.Any(x => x.SiteId is null) ? null : switches.Select(x => x.SiteId!.Value).ToHashSet();
            foreach (var i in items.OfType<JsonObject>())
            {
                if ((string?)i["code"] is { } code && (string?)i["source"] is { } source)
                    result.Add(new DeclaredReport(code, (string?)i["name"] ?? code, source, c.PackCode, c.Content, sites));
            }
        }

        return result;
    }

    private async Task<IReadOnlySet<string>> LoadAsync(CancellationToken ct)
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in await AllAsync(ct))
        {
            if (JsonNode.Parse(c.Content) is not JsonObject o || o["report_definitions"] is not JsonArray items) continue;
            foreach (var i in items.OfType<JsonObject>())
            {
                if ((string?)i["code"] is { } code) codes.Add(code);
            }
        }

        return codes;
    }

    private async Task<IReadOnlyList<PackContentInForceItem>> LoadContentsAsync(CancellationToken ct)
    {
        var on = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.EffectiveTo == null && x.State == "on").Select(x => new { x.PackId, x.ContentVersionId, x.SiteId })
            .ToListAsync(ct);
        if (on.Count == 0) return [];
        var packs = on.Select(x => x.PackId).Distinct().ToList();
        var versions = await db.Set<PackContentVersion>().AsNoTracking().Where(v => packs.Contains(v.PackId) && v.Content != null)
            .Select(v => new { v.Id, v.PackId, v.EffectiveFrom, v.CreatedAt }).ToListAsync(ct);
        var todays = new Dictionary<Guid, DateOnly>();
        var effective = new List<Guid>();
        foreach (var x in on)
        {
            if (x.ContentVersionId is { } pinned && versions.Any(v => v.Id == pinned))
            {
                effective.Add(pinned);
                continue;
            }

            var key = x.SiteId ?? Guid.Empty;
            if (!todays.TryGetValue(key, out var today)) todays[key] = today = await PackNoticeService.LocalTodayAsync(db, clock, x.SiteId, ct);
            var inForce = versions.Where(v => v.PackId == x.PackId && v.EffectiveFrom <= today)
                .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).FirstOrDefault();
            if (inForce is not null) effective.Add(inForce.Id);
        }

        effective = [.. effective.Distinct()];
        if (effective.Count == 0) return [];
        var contents = await (from v in db.Set<PackContentVersion>().AsNoTracking()
                              join p in db.Set<Pack>().AsNoTracking() on v.PackId equals p.Id
                              where effective.Contains(v.Id)
                              select new { v.Id, v.PackId, p.Code, v.EffectiveFrom, v.CreatedAt, v.Content }).ToListAsync(ct);
        return
        [
            .. contents.OrderBy(c => c.Code, StringComparer.Ordinal).ThenByDescending(c => c.EffectiveFrom).ThenByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
                .Select(c => new PackContentInForceItem(c.PackId, c.Code, c.Id, c.Content!)),
        ];
    }
}
