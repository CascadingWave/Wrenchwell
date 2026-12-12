using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Packs.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 12 R1b (SAF-12; spec R1 section 2.1; S4, S30): the notices handler. A notice is content data of the pack version (read by the notice
/// routes from the content versions, in force by its own effective date); the validator holds its shape (placeholder or supplied text,
/// statements marked counsel_to_confirm). Nothing else is written at load time.
/// </summary>
public sealed class NoticesPackHandler : IPackContentHandler
{
    public string Key => "notices";

    public int Order => 10;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value) => [];

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>One version of a notice of a pack, from one content version (spec 2.1).</summary>
public sealed record PackNoticeVersion(Guid PackId, Guid ContentVersionId, string Code, int Version, DateOnly EffectiveFrom, JsonObject Item)
{
    /// <summary>Run 15 R5 (FDA-01-AC1, E10): the content version text the notice was read from (shown with the notice).</summary>
    public string? ContentVersion { get; init; }
}

/// <summary>
/// Run 12 R1b (SAF-12 AC1 to AC6; S4; L5, L6, F557, F560): the applicability notices of packs. In force = per (pack, notice code) the version
/// with the latest effective date not after the local date (the site's zone, or the organization's zone for an organization switch) of
/// IClock, over every content version of the pack. A newer version never blocks use of a pack that is on (AC6): it is answered by the notice
/// route for re-confirmation. A confirmation of the version in force is audited config.packnotice.confirmed once (a replay writes nothing).
/// </summary>
public sealed class PackNoticeService(AppDbContext db, IClock clock, IAuditWriter audit, IAccessEvaluator access, IActorContext actor, IPackSwitches switches)
{
    /// <summary>The notice versions of the packs (all their content versions).</summary>
    public static async Task<List<PackNoticeVersion>> VersionsAsync(AppDbContext db, IReadOnlyCollection<Guid>? packIds, CancellationToken ct)
    {
        // Run 12 R1 review item 7: only content->notices leaves the database (never the whole content document per call)
        var q = db.Database.SqlQuery<NoticesRow>($"""
            SELECT v.id AS "Id", v.pack_id AS "PackId", v.version AS "Version", (v.content -> 'notices')::text AS "Notices"
            FROM platform.pack_content_version v
            WHERE jsonb_typeof(v.content -> 'notices') = 'array'
            """);
        if (packIds is not null) q = q.Where(v => packIds.Contains(v.PackId));
        var rows = await q.ToListAsync(ct);
        var result = new List<PackNoticeVersion>();
        foreach (var r in rows)
        {
            if (JsonNode.Parse(r.Notices) is not JsonArray notices) continue;
            foreach (var n in notices.OfType<JsonObject>())
            {
                if ((string?)n["code"] is not { } code || n["version"] is not JsonValue vv || !vv.TryGetValue<int>(out var version)) continue;
                if ((string?)n["effective_from"] is not { } from
                    || !DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
                result.Add(new PackNoticeVersion(r.PackId, r.Id, code, version, date, n) { ContentVersion = r.Version });
            }
        }

        return result;
    }

    private sealed class NoticesRow
    {
        public Guid Id { get; set; }

        public Guid PackId { get; set; }

        public string? Version { get; set; }

        public string Notices { get; set; } = "[]";
    }

    /// <summary>Per (pack, code) the notice version in force on <paramref name="date"/>; a code with no version in force yet is absent.</summary>
    /// <summary>Run 15 R3 (REC-43): whether a switch-on must confirm the notice (every notice, unless its content says confirm_at_switch_on false).</summary>
    public static bool NeedsConfirmation(PackNoticeVersion n) =>
        !(n?.Item["confirm_at_switch_on"] is JsonValue v && v.TryGetValue<bool>(out var b) && !b);

    public static List<PackNoticeVersion> InForce(IEnumerable<PackNoticeVersion> versions, DateOnly date)
    {
        var result = new List<PackNoticeVersion>();
        foreach (var g in versions.GroupBy(v => (v.PackId, v.Code)))
        {
            var list = g.ToList();
            if (LayoutVersionResolver.InForce(list.Select(v => new PackDatedVersion(v.Version, v.EffectiveFrom)), date) is { } n)
                result.Add(list.Where(v => v.Version == n).OrderByDescending(v => v.EffectiveFrom).First());
        }

        return result;
    }

    /// <summary>The local date of now at the site (its zone), or at the organization (its default zone) when <paramref name="siteId"/> is null.</summary>
    public static async Task<DateOnly> LocalTodayAsync(AppDbContext db, IClock clock, Guid? siteId, CancellationToken ct)
    {
        if (siteId is { } s)
        {
            var zone = await db.Set<Site>().AsNoTracking().Where(x => x.Id == s).Select(x => x.TimeZone).SingleAsync(ct);
            return LocalDate(clock.UtcNow, zone);
        }

        return await BusinessDate.DateOfAsync(db, clock.UtcNow, ct);
    }

    public static DateOnly LocalDate(DateTimeOffset instant, string zone) => LayoutVersionResolver.LocalDate(instant, zone);

    /// <summary>GET /packs/notices?siteId= (L6): the notices in force at the site for the packs on there; an unknown, foreign or out-of-scope site, and a site with no notice in force, answer the unknown-site 404.</summary>
    public async Task<IReadOnlyList<PackNoticeView>> NoticesAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site || !await VisibleSiteAsync(site, null, ct)) throw new NotFoundException("Site");
        var today = await LocalTodayAsync(db, clock, site, ct);
        var packs = await db.Set<Pack>().AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var inForce = InForce(await VersionsAsync(db, null, ct), today);
        var active = await switches.ActiveAsync([.. inForce.Select(n => packs[n.PackId].Code).Distinct()], site, ct);
        var result = new List<PackNoticeView>();
        foreach (var n in inForce.Where(n => active.Contains(packs[n.PackId].Code)).OrderBy(n => packs[n.PackId].Name).ThenBy(n => n.Code, StringComparer.Ordinal))
        {
            result.Add(View(n, packs[n.PackId], await ConfirmedAsync(n.PackId, site, n.Code, n.Version, ct)));
        }

        if (result.Count == 0) throw new NotFoundException("Site");
        return result;
    }

    /// <summary>GET /packs/active?siteId= (SAF-13): the codes of the packs in force at the site; an unknown or out-of-scope site answers 404.</summary>
    public async Task<ActivePacksView> ActiveAsync(Guid? siteId, CancellationToken ct = default)
    {
        if (siteId is not { } site || !await VisibleSiteAsync(site, null, ct)) throw new NotFoundException("Site");
        var codes = await db.Set<Pack>().AsNoTracking().Where(p => p.Code != PackSwitchService.CorePack).Select(p => p.Code).ToListAsync(ct);
        var active = await switches.ActiveAsync(codes, site, ct);
        return new ActivePacksView(site, [.. active.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// POST /packs/{packId}/notices/confirm (SAF-12 AC5, AC6): the version in force of a notice of a pack that is on at the site (or the
    /// organization) is confirmed, audited config.packnotice.confirmed with the code and version; the same confirmation again writes nothing.
    /// An unknown pack, a pack off there and a notice code the pack does not have all answer the unknown-pack 404; another version is 422
    /// notice_version_stale.
    /// </summary>
    public async Task<PackNoticeView> ConfirmAsync(Guid packId, ConfirmPackNotice req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        var pack = await db.Set<Pack>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == packId && p.Code != PackSwitchService.CorePack, ct) ?? throw new NotFoundException("Pack");
        var errors = new Dictionary<string, string[]>();
        var code = req.Code?.Trim();
        if (string.IsNullOrEmpty(code)) errors["code"] = ["Name the notice you confirm."];
        if (req.Version is not { } version || version < 1) errors["version"] = ["Give the notice version you read."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (req.SiteId is { } s && !await VisibleSiteAsync(s, $"{Areas.Configuration}.{Actions.Edit}", ct)) throw new NotFoundException("Pack");
        // Run 12 R6 cluster H (F883, RS roles, conservative): an organization-wide confirmation (no site) needs configuration.edit at ALL sites
        // (the principal's own grant); a one-site administrator is refused 403 (the pipeline's one security.access_denied row), nothing written
        if (req.SiteId is null && !await HoldsAllSitesEditAsync(access, actor, ct))
            throw new ForbiddenException("You can confirm an organization-wide notice only with configuration.edit at all sites.");
        if (!await switches.IsActiveAsync(pack.Code, req.SiteId, ct)) throw new NotFoundException("Pack");
        var today = await LocalTodayAsync(db, clock, req.SiteId, ct);
        var notice = InForce(await VersionsAsync(db, [packId], ct), today).FirstOrDefault(n => n.Code == code) ?? throw new NotFoundException("Pack");
        if (notice.Version != req.Version) throw StaleNotice(notice.Version);

        // A1 replay and concurrency: one confirmation per pack, site, code and version
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"wrenchwell.packnotice:{db.ScopeOrgId}:{packId}:{req.SiteId}:{code}"}, 0))", ct);
        if (!await ConfirmedAsync(packId, req.SiteId, notice.Code, notice.Version, ct))
        {
            string? siteName = req.SiteId is { } site
                ? await db.Set<LocationNode>().AsNoTracking().Where(n => n.Id == site).Select(n => n.Name).SingleOrDefaultAsync(ct)
                : null;
            await audit.WriteAsync(new AuditEntry(PackNoticeEvents.Confirmed, "pack", packId, null,
                new { pack = pack.Code, code = notice.Code, version = notice.Version, effective_from = notice.EffectiveFrom, site = siteName, content_version_id = notice.ContentVersionId },
                null, SiteId: req.SiteId), ct);
        }

        return View(notice, pack, true);
    }

    public static CodedException StaleNotice(int inForce) =>
        new(422, PackNoticeCodes.VersionStale, $"The applicability notice in force is version {inForce}; read it and confirm that version.");

    /// <summary>The switch-on refusals carry the notice to read (the packs screen shows it in its dialog and sends the confirmation back).</summary>
    public static CodedException StaleNotice(PackNoticeVersion n, Pack pack) =>
        new(422, PackNoticeCodes.VersionStale, $"The applicability notice in force is version {n.Version}; read it and confirm that version.",
            new Dictionary<string, object?> { ["notice"] = View(n, pack, false) });

    public static CodedException ConfirmationRequired(PackNoticeVersion n, Pack pack) =>
        new(422, PackNoticeCodes.ConfirmationRequired, $"Confirm the applicability notice (version {n.Version}) before turning this pack on.",
            new Dictionary<string, object?> { ["notice"] = View(n, pack, false) });

    /// <summary>Whether this version of the notice was confirmed for the pack at the site: at a switch-on (pack_switch.changed) or later (config.packnotice.confirmed).</summary>
    private async Task<bool> ConfirmedAsync(Guid packId, Guid? siteId, string code, int version, CancellationToken ct)
    {
        var one = JsonSerializer.Serialize(new { code, version });
        var atSwitch = JsonSerializer.Serialize(new { notice_confirmations = new[] { new { code, version } } });
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM audit.audit_event e WHERE e.entity_id = {packId} AND e.site_id IS NOT DISTINCT FROM {siteId}
              AND ((e.action = {PackNoticeEvents.Confirmed} AND e.new_value @> {one}::jsonb) OR (e.action = {ConfigEvents.PackSwitchChanged} AND e.new_value @> {atSwitch}::jsonb))) AS "Value"
            """).SingleAsync(ct);
    }

    /// <summary>
    /// Run 12 R6 cluster H (F883): the caller holds its OWN configuration.edit grant at all sites (an organization-wide decision; a delegated
    /// grant never gives all sites, <see cref="EffectiveAccess.OwnSitesFor"/>). A non-evaluated actor (the system jobs) is not site-scoped.
    /// </summary>
    internal static async Task<bool> HoldsAllSitesEditAsync(IAccessEvaluator access, IActorContext actor, CancellationToken ct) =>
        !ActorKinds.IsEvaluated(actor.ActorKind)
        || (await access.ForUserAsync(actor.ActorId, null, ct)).OwnSitesFor($"{Areas.Configuration}.{Actions.Edit}") is { AllSites: true };

    /// <summary>A site of the organization the caller may see: any grant there (or the given permission there); a job or an all-sites grant sees every site.</summary>
    private async Task<bool> VisibleSiteAsync(Guid siteId, string? permission, CancellationToken ct)
    {
        if (!await db.Set<Site>().AsNoTracking().AnyAsync(s => s.Id == siteId, ct)) return false;
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return true;
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        IEnumerable<SiteSet> sets = permission is null ? granted.Grants.Values : granted.SitesFor(permission) is { } one ? [one] : [];
        return sets.Any(s => s.AllSites || s.SiteIds.Contains(siteId));
    }

    internal static PackNoticeView View(PackNoticeVersion n, Pack pack, bool confirmed)
    {
        var statements = (n.Item["statements"] as JsonArray)?.OfType<JsonObject>()
            .Select(s => new PackNoticeStatementView((string?)s["code"] ?? string.Empty, (string?)s["text"] ?? string.Empty, (bool?)s["counsel_to_confirm"] ?? false,
                (string?)s["group"] ?? "statement")).ToList() ?? [];
        // Run 14 R1 (F1306): the behaviours the switch turns on, shown with the notice
        var turnsOn = (n.Item["turns_on"] as JsonArray)?.OfType<JsonObject>()
            .Select(t => new PackNoticeTurnsOnView((string?)t["code"] ?? string.Empty, (string?)t["label"] ?? string.Empty)).ToList() ?? [];
        return new PackNoticeView(pack.Id, pack.Code, pack.Name, n.Code, n.Version, n.EffectiveFrom, (string?)n.Item["citation"] ?? string.Empty,
            (string?)n.Item["text_status"] ?? "placeholder", (string?)n.Item["body"], statements, confirmed, turnsOn) { ContentVersion = n.ContentVersion };
    }
}
