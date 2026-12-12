using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Run 14 R1 (REF-02, RR4, F6, RS-9; spec R1 3.2, 4.2): moving an organization or a site to a newer content version of a pack that is on.
/// The preview lists what changes by manifest key, the notices to confirm, what this build applies and what it does not yet apply, and the
/// open regulated clocks (they keep their start-date template version and due date: adopt never moves a running clock) with a preview hash.
/// The adopt is one person's act (configuration.edit as the switch; RS-9, Rulings for Scott), refused 409 preview_stale when the hash
/// recomputed under the pack lock differs, 409 already_on_version, 409 pack_not_active, 422 version_not_newer; it closes the open switch row
/// and opens one pinned to the newer version (the switch history keeps both), audited config.pack_content.adopted, and runs the observers'
/// additive OnContentAdoptedAsync hooks in the same unit of work. Pack-neutral: no pack branch.
/// </summary>
public sealed class PackContentAdoptService(AppDbContext db, IAuditWriter audit, IRefusalAudit refusals, IClock clock, IEnumerable<IPackSwitchObserver> observers,
    IEnumerable<IPackSwitchBlocker> blockers, IAccessEvaluator access, IActorContext actor)
{
    /// <summary>The manifest keys whose additions this build applies on an adopt (the observers' additive hooks).</summary>
    public static readonly string[] AppliedKeys = ["asset_classes", "attribute_definitions", "config_lists", "report_definitions", "dashboard_tiles", "notices", "ruleSets",
        "clock_templates", "review_task_templates", "work_order_types", "work_order_templates", // Run 14 R4 (REF-41-AC4): pack work order types and templates. Run 14 R3 (RR12, F1354): changed clock templates become new versions, new codes and review templates are added
        "checklist_templates", "flag_definitions", // Run 15 R5 (PD25, RC4, D3): additions applied; a changed existing template or flag is kept as it is (listed in Kept)
        "custom_fields"]; // Run 15 R6 (FDA-21, O1, RC12): the provisioner now has its adopt hook (additions only)

    private const string ReviewTemplatesKey = "review_task_templates";

    /// <summary>
    /// Run 15 R5 (PD25, RC4, D3; FDA-03): the applied keys whose CHANGED existing items are kept as they are (never overwritten: a licensee's own
    /// checklist and a flag in use stay); reported in Kept with their diff. review_task_templates keeps its own rule (not yet applied when changed).
    /// </summary>
    public static readonly string[] AdditionsOnlyKeys = ["checklist_templates", "flag_definitions"];

    private static readonly string[] MetaKeys =
        ["version", "citation", "effectiveFrom", "releasedOn", "summary", "contentStatus", "unverifiedReason", "gateRecord", "strictCitations", "starterLabel"];

    public async Task<PackAdoptPreview> PreviewAsync(Guid packId, Guid? siteId, Guid toVersionId, CancellationToken ct = default)
    {
        var (pack, current) = await ScopeAsync(packId, siteId, ct);
        return await BuildAsync(pack, current, siteId, toVersionId, ct);
    }

    public async Task<PackAdoptResult> AdoptAsync(Guid packId, AdoptPackContent req, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);
        if (!RegulatedActorGuard.IsAllowed(actor.ActorKind, actor.Source))
        {
            await refusals.WriteAsync(new AuditEntry(ConfigEvents.PackContentAdoptRefused, "pack", packId, null,
                new { reason_code = RegulatedActorGuard.Code, actor_kind = actor.ActorKind.ToString(), source = actor.Source, to_version_id = req.ToVersionId }), ct);
            throw new CodedException(403, RegulatedActorGuard.Code, "Only a person can adopt newer pack content.");
        }

        var siteId = req.Scope == "site" ? req.SiteId : null;
        var errors = new Dictionary<string, string[]>();
        if (req.Scope is not ("organization" or "site")) errors["scope"] = ["Choose organization or site."];
        if (req.Scope == "site" && req.SiteId is null) errors["siteId"] = ["Choose a site."];
        var reason = (req.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) errors["reason"] = ["Give a reason for the change."];
        else if (reason.Length > 500) errors["reason"] = ["Keep the reason to 500 characters."];
        if (req.ToVersionId is not { } toId) errors["toVersionId"] = ["Choose the content version to adopt."];
        if (string.IsNullOrWhiteSpace(req.PreviewHash)) errors["previewHash"] = ["Preview the change first; the adopt names the preview it confirms."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // the switch path's lock order: the advisory lock of the pack and scope, then the open switch rows FOR UPDATE
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"wrenchwell.packswitch:{db.ScopeOrgId}:{packId}:{siteId}"}, 0))", ct);
        var (pack, current) = await ScopeAsync(packId, siteId, ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM app.pack_switch WHERE pack_id = {packId} AND effective_to IS NULL AND (site_id IS NULL OR site_id = {siteId}) FOR UPDATE", ct);
        await db.Entry(current).ReloadAsync(ct);
        if (current.EffectiveTo is not null || current.State != "on") throw new CodedException(409, "pack_not_active", "The pack is not on here.");
        if (current.ContentVersionId == req.ToVersionId)
        {
            // the same adopt again (this pin came from an adopt to this version): 409; a version pinned by the switch-on itself is not newer: 422.
            // Run 14 review fix R1-4: only an adopt of THIS scope and site counts (another site's adopt does not make a switch-on pin an adopt)
            var scopeSite = siteId?.ToString() ?? string.Empty;
            var adoptedTo = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM audit.audit_event e WHERE e.action = {ConfigEvents.PackContentAdopted} AND e.entity_id = {packId}
                AND e.new_value ->> 'to_version_id' = {req.ToVersionId.ToString()}
                AND e.new_value ->> 'scope' = {req.Scope} AND coalesce(e.new_value ->> 'site_id', '') = {scopeSite}
                """).SingleAsync(ct);
            if (adoptedTo > 0) throw new CodedException(409, "already_on_version", "This content version is already in force here.");
            throw new CodedException(422, "version_not_newer", "This content version is not newer than the one in force here.");
        }
        var preview = await BuildAsync(pack, current, siteId, req.ToVersionId!.Value, ct);
        if (!string.Equals(preview.PreviewHash, req.PreviewHash?.Trim(), StringComparison.Ordinal))
        {
            await refusals.WriteAsync(new AuditEntry(ConfigEvents.PackContentAdoptRefused, "pack", packId, null,
                new { reason_code = "preview_stale", pack = pack.Code, site_id = siteId, from_version = preview.From, to_version = preview.To }, reason, SiteId: siteId), ct);
            throw new CodedException(409, "preview_stale", "The content changed since your preview; preview again.");
        }

        foreach (var n in preview.NoticesToConfirm)
        {
            var given = req.NoticeConfirmations?.FirstOrDefault(c => string.Equals(c?.Code?.Trim(), n.Code, StringComparison.Ordinal));
            if (given is null) throw new CodedException(422, PackNoticeCodes.ConfirmationRequired, $"Read and confirm notice {n.Code} version {n.Version} first.");
            if (given.Version != n.Version) throw new CodedException(422, PackNoticeCodes.VersionStale, $"The notice in force is version {n.Version}; confirm that version.");
        }

        var now = clock.UtcNow;
        if (now <= current.EffectiveFrom) now = current.EffectiveFrom.AddMilliseconds(1);
        var fromVersionId = current.ContentVersionId;
        current.EffectiveTo = now;
        await db.SaveChangesAsync(ct);
        db.Add(new PackSwitch
        {
            Id = Ids.New(), PackId = packId, Scope = current.Scope, SiteId = siteId, State = "on", ChangeReason = reason, EffectiveFrom = now, ContentVersionId = req.ToVersionId,
        });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry(ConfigEvents.PackContentAdopted, "pack", packId,
            new { pack = pack.Code, content_version_id = fromVersionId, content_version = preview.From },
            new
            {
                pack = pack.Code, scope = req.Scope, site_id = siteId, from_version_id = fromVersionId, from_version = preview.From, to_version_id = req.ToVersionId, to_version = preview.To,
                applied = preview.AppliedByThisBuild, not_yet_applied = preview.NotYetApplied, kept = preview.Kept, preview_hash = preview.PreviewHash,
                open_regulated_clocks = preview.OpenRegulatedClocks.Select(c => new { clock_id = c.ClockId, template = c.TemplateCode, kept_due = c.DueNow }).ToList(),
                notice_confirmations = preview.NoticesToConfirm.Select(n => new { code = n.Code, version = n.Version }).ToList(),
            }, reason, SiteId: siteId), ct);
        foreach (var o in observers) await o.OnContentAdoptedAsync(packId, pack.Code, siteId, fromVersionId ?? Guid.Empty, req.ToVersionId!.Value, now, ct);
        return new PackAdoptResult(packId, req.Scope!, siteId, preview.From, preview.To, preview.AppliedByThisBuild, preview.NotYetApplied) { Kept = preview.Kept };
    }

    // ------------------------------------------------------------------------------------------------ support

    /// <summary>The pack (not core) and the open switch row of the scope that is on; the caller holds configuration.edit there (all sites for the organization).</summary>
    private async Task<(Pack Pack, PackSwitch Current)> ScopeAsync(Guid packId, Guid? siteId, CancellationToken ct)
    {
        var pack = await db.Set<Pack>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == packId && p.Code != PackSwitchService.CorePack, ct) ?? throw new NotFoundException("Pack");
        if (siteId is { } s)
        {
            if (!await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == s, ct)) throw new NotFoundException("Site");
            // RS isolation: a site where the caller holds no configuration.edit is the unknown-site 404 (no oracle, spec R1 4.2 and 8)
            if (ActorKinds.IsEvaluated(actor.ActorKind) && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Configuration, Actions.Edit, s))
                throw new NotFoundException("Site");
        }
        else if (!await PackNoticeService.HoldsAllSitesEditAsync(access, actor, ct))
            throw new ForbiddenException("You can adopt pack content for the whole organization only with configuration.edit at all sites.");

        var current = await db.Set<PackSwitch>().SingleOrDefaultAsync(x => x.PackId == packId && x.SiteId == siteId && x.EffectiveTo == null, ct);
        if (current is null || current.State != "on") throw new CodedException(409, "pack_not_active", "The pack is not on here.");
        return (pack, current);
    }

    private async Task<PackAdoptPreview> BuildAsync(Pack pack, PackSwitch current, Guid? siteId, Guid toVersionId, CancellationToken ct)
    {
        var to = await db.Set<PackContentVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == toVersionId && v.PackId == pack.Id, ct) ?? throw new NotFoundException("Content version");
        var from = current.ContentVersionId is { } fid ? await db.Set<PackContentVersion>().AsNoTracking().SingleOrDefaultAsync(v => v.Id == fid, ct) : null;
        if (from is not null && !Newer(to.Version, from.Version)) throw new CodedException(422, "version_not_newer", $"Version {to.Version} is not newer than {from.Version}.");
        var today = await PackNoticeService.LocalTodayAsync(db, clock, siteId, ct);
        if (to.EffectiveFrom > today) throw new CodedException(422, "version_not_effective", $"Version {to.Version} takes effect on {to.EffectiveFrom:yyyy-MM-dd}.");

        var a = from?.Content is { } fc ? JsonNode.Parse(fc) as JsonObject : null;
        var b = to.Content is { } tc ? JsonNode.Parse(tc) as JsonObject : null;
        var items = new List<PackAdoptKeyDiff>();
        foreach (var key in (a?.Select(p => p.Key) ?? []).Concat(b?.Select(p => p.Key) ?? []).Distinct().Where(k => !MetaKeys.Contains(k)).Order(StringComparer.Ordinal))
        {
            var oldItems = Keyed(a?[key]);
            var newItems = Keyed(b?[key]);
            var added = newItems.Keys.Except(oldItems.Keys).Order(StringComparer.Ordinal).ToList();
            var removed = oldItems.Keys.Except(newItems.Keys).Order(StringComparer.Ordinal).ToList();
            var changed = newItems.Keys.Intersect(oldItems.Keys).Where(k => !JsonNode.DeepEquals(oldItems[k], newItems[k])).Order(StringComparer.Ordinal).ToList();
            if (added.Count + removed.Count + changed.Count > 0)
                items.Add(new PackAdoptKeyDiff(key, added, changed, removed) { ChangedDetail = ChangedDetail(a, b, key) });
        }

        // Run 14 review fix R3-4: review_task_templates applies additions only (a changed existing review template is kept as it is), so a key with
        // changed items is reported not yet applied; clock templates reconcile their changes (new versions, start rule) and stay applied
        bool Applies(PackAdoptKeyDiff i) => AppliedKeys.Contains(i.Key) && !(i.Key == ReviewTemplatesKey && i.Changed.Count > 0);
        var applied = items.Where(Applies).Select(i => i.Key).ToList();
        var notYet = items.Where(i => !Applies(i)).Select(i => i.Key).ToList();
        // Run 15 R5 (PD25, RC4, D3): an additions-only key with changed existing items keeps them (a changed or re-versioned item is matched by code)
        var kept = items.Where(i => AdditionsOnlyKeys.Contains(i.Key) && i.ChangedDetail.Count > 0).Select(i => i.Key).ToList();

        // notices of the newer content whose version the scope has not confirmed (in force on today's local date in the newer content)
        var oldNotices = Notices(a);
        var notices = Notices(b).Where(n => !oldNotices.Contains(n)).Select(n => new PackNoticeRef(n.Code, n.Version)).ToList();

        // the open regulated clocks under the pack at the sites concerned: listed at sites the caller holds configuration.edit at, counted elsewhere
        var granted = ActorKinds.IsEvaluated(actor.ActorKind) ? await access.ForUserAsync(actor.ActorId, null, ct) : null;
        var clocks = new List<PackAdoptClock>();
        var hidden = 0;
        foreach (var bl in blockers)
        {
            foreach (var item in await bl.FindAsync(pack.Code, siteId, ct))
            {
                if (item.Kind != PackBlockKinds.OpenRegulatedClock) continue;
                if (granted is not null && !granted.HasForSite(Areas.Configuration, Actions.Edit, item.SiteId)) { hidden++; continue; }
                var c = await db.Set<WorkOrderClock>().AsNoTracking().Where(x => x.Id == item.RecordId)
                    .Join(db.Set<ClockTemplate>().AsNoTracking(), x => x.ClockTemplateId, t => t.Id, (x, t) => new { x.Id, t.Code, x.StartLocalDate, x.DueLocalDate }).SingleOrDefaultAsync(ct);
                if (c is not null) clocks.Add(new PackAdoptClock(c.Id, c.Code, c.StartLocalDate, c.DueLocalDate, null));
            }
        }

        clocks = [.. clocks.OrderBy(c => c.ClockId)];
        var hash = Hash(new
        {
            pack = pack.Id, site = siteId, from = from?.Id, to = to.Id, items = items.Select(i => new { i.Key, i.Added, i.Changed, i.Removed, i.ChangedDetail }),
            notices = notices.Select(n => new { n.Code, n.Version }), clocks = clocks.Select(c => c.ClockId), hidden, kept,
        });
        return new PackAdoptPreview(pack.Id, from?.Version, to.Version, to.EffectiveFrom, items, notices, applied, notYet, clocks, hidden, hash) { Kept = kept };
    }

    /// <summary>
    /// Run 15 R5 (FDA-03-AC1, spec 3.4, D1): the items of <paramref name="key"/> present in both versions (matched by code, the version suffix
    /// aside) whose content differs: old and new value as JSON text, old and new citation, old and new effective date (the item's, else the file's).
    /// </summary>
    public static List<PackAdoptChange> ChangedDetail(JsonObject? a, JsonObject? b, string key) // Run 15 G4 CR1-3: public for its pure test
    {
        static Dictionary<string, JsonObject> ByCode(JsonNode? n)
        {
            var d = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            if (n is not JsonArray arr) return d;
            foreach (var o in arr.OfType<JsonObject>())
            {
                var id = ItemId(o);
                if (id is not null) d[id] = o; // the last of a code wins (a file keeps one item per code)
            }

            return d;
        }

        var oldItems = ByCode(a?[key]);
        var newItems = ByCode(b?[key]);
        var list = new List<PackAdoptChange>();
        foreach (var code in newItems.Keys.Intersect(oldItems.Keys).Order(StringComparer.Ordinal))
        {
            var o = oldItems[code];
            var n = newItems[code];
            if (JsonNode.DeepEquals(o, n)) continue;
            list.Add(new PackAdoptChange(code, o.ToJsonString(), n.ToJsonString(), Text(o["citation"]), Text(n["citation"]),
                Text(o["effective_from"]) ?? Text(a?["effectiveFrom"]), Text(n["effective_from"]) ?? Text(b?["effectiveFrom"])));
        }

        return list;
    }

    /// <summary>Run 15 G4 (CR1-3): a JSON string value, anything else (number, object, array, absent) null; never throws.</summary>
    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>An item's identity: its code, key, name or record_type_code (the first string one).</summary>
    private static string? ItemId(JsonObject o) => Text(o["code"]) ?? Text(o["key"]) ?? Text(o["name"]) ?? Text(o["record_type_code"]);

    private static Dictionary<string, JsonNode?> Keyed(JsonNode? n)
    {
        var d = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (n is not JsonArray arr) return n is null ? d : new() { ["(value)"] = n };
        var i = 0;
        foreach (var item in arr)
        {
            var id = item is JsonObject o ? ItemId(o) : null; // Run 15 G4 (CR1-3): a non-string identity field never throws
            var key = id is null ? $"#{i}" : id + (item is JsonObject o2 && o2["version"] is JsonValue v ? "@" + v.ToJsonString() : item is JsonObject o3 && o3["layout_version"] is JsonValue lv ? "@" + lv.ToJsonString() : string.Empty);
            d[key] = item;
            i++;
        }

        return d;
    }

    private static HashSet<(string Code, int Version)> Notices(JsonObject? content)
    {
        var set = new HashSet<(string, int)>();
        if (content?["notices"] is not JsonArray arr) return set;
        foreach (var n in arr.OfType<JsonObject>())
            if ((string?)n["code"] is { } code && n["version"] is JsonValue v && v.TryGetValue<int>(out var ver)) set.Add((code, ver));
        return set;
    }

    /// <summary>Whether <paramref name="candidate"/> is a newer dotted version than <paramref name="current"/> (numeric parts compared).</summary>
    public static bool Newer(string candidate, string current) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(current, out var b) ? a > b : string.CompareOrdinal(candidate, current) > 0;

    private static string Hash(object o) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o))));
}
