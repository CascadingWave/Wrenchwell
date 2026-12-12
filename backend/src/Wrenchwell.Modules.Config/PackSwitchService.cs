using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Microsoft.Extensions.DependencyInjection;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Config;

/// <summary>
/// Pack switches per organization and per site (PLT-12, ref-plt-pack-switches). A switch row is dated: a change closes
/// the current row (effective_to) and adds a new one, so the history stays. A site override wins over the organization
/// switch for that site only (AC2). Every change needs a reason (AC3). Switching a pack off hides its content; nothing
/// is deleted, so records created under it are kept and stay exportable. No row means off.
/// </summary>
/// <remarks>
/// Run 9 R7 (PEN-52, AM-09; D23, RS; contract R7Support T7): a switch-off that would take the pack out of force at a site is refused 409
/// pack_switch_blocked while items under the pack are open there (open permits, open regulated clocks, pending required signatures, open
/// holds, found by the <see cref="IPackSwitchBlocker"/> set). An organization switch-off checks the sites whose effective state comes from the
/// organization row (no site override); a site switch-off checks that site; switching on is never blocked. The switch rows of the pack are
/// locked FOR UPDATE first (pack-owned creation reads them FOR SHARE, <see cref="PackActivityGuard"/>). Items at sites the caller cannot see
/// (configuration.view) are counted, never listed. The refusal is audited config.pack_switch.blocked in its own committed unit of work; nothing
/// of app.pack_switch changes. The switch path never writes a signature row.
/// </remarks>
public sealed class PackSwitchService(AppDbContext db, IAuditWriter audit, IConfigChangeLog changes, IClock clock, IEnumerable<IPackSwitchObserver> observers,
    IEnumerable<IPackSwitchBlocker> blockers, IAccessEvaluator access, IActorContext actor, ConfigSideEffects side, IRecordVisibility visibility) : IPackSwitches
{
    /// <summary>The most blocking items listed in one answer (the counts always cover all of them).</summary>
    public const int ListedMax = 200;

    public const string CorePack = "core";
    public const string RegulatedRecords = RegulatedRecordsPack.Code; // Run 15 R1 (F1606): one constant
    public static readonly string[] States = ["on", "off"];

    public async Task<IReadOnlyList<PackSwitchView>> ListAsync(CancellationToken ct = default)
    {
        var packs = await db.Set<Pack>().Where(p => p.Code != CorePack).OrderBy(p => p.Name).ToListAsync(ct);
        var switches = await db.Set<PackSwitch>().Where(s => s.EffectiveTo == null).ToListAsync(ct);
        var sites = await SitesAsync(ct);
        var withContent = await db.Set<PackContentVersion>().Select(v => v.PackId).Distinct().ToListAsync(ct);
        var userIds = switches.Select(s => s.CreatedBy).Distinct().ToList();
        var names = await db.Set<AppUser>().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        return packs.Select(p => View(p, switches, sites, withContent.Contains(p.Id), names)).ToList();
    }

    public async Task<PackSwitchView> SetAsync(Guid packId, SetPackSwitch req, CancellationToken ct = default)
    {
        var pack = await db.Set<Pack>().SingleOrDefaultAsync(p => p.Id == packId && p.Code != CorePack, ct) ?? throw new NotFoundException("Pack");
        var siteScope = req.Scope == "site";
        var sites = await SitesAsync(ct);
        string? siteName = null;
        // Run 12 R1b (SAF-13 AC4, AC5): the site is resolved first (a foreign or unknown site is the unknown-site 404) and a site switch needs
        // configuration.edit AT that site (an administrator of Plant 2 only cannot switch Plant 1: 403, nothing written)
        if (siteScope && req.SiteId is { } wanted)
        {
            if (!sites.TryGetValue(wanted, out siteName)) throw new NotFoundException("Site");
            if (ActorKinds.IsEvaluated(actor.ActorKind)
                && !(await access.ForUserAsync(actor.ActorId, null, ct)).HasForSite(Areas.Configuration, Actions.Edit, wanted))
                throw new ForbiddenException("You can change pack switches only at the sites where you hold configuration.edit.");
        }

        // Run 12 R6 cluster H (F883, RS roles, conservative): an organization-scope switch needs configuration.edit at ALL sites (own grant); a
        // one-site administrator is refused 403 before anything is read or written (the pipeline's one security.access_denied row)
        if (req.Scope == "organization" && !await PackNoticeService.HoldsAllSitesEditAsync(access, actor, ct))
            throw new ForbiddenException("You can change a pack switch for the whole organization only with configuration.edit at all sites.");

        var siteId = siteScope ? req.SiteId : null;
        // Run 12 R1b (SAF-12 AC2): a switch-on confirms every applicability notice in force there (checked before the reason)
        IReadOnlyList<PackNoticeVersion> notices = [];
        if (req.State == "on" && (!siteScope || siteId is not null))
        {
            var today = await PackNoticeService.LocalTodayAsync(db, clock, siteId, ct);
            notices = PackNoticeService.InForce(await PackNoticeService.VersionsAsync(db, [packId], ct), today);
            // Run 15 R3 (REC-43): a notice whose content says confirm_at_switch_on false (the validation statement) is shown, never a switch-on gate
            foreach (var n in notices.Where(PackNoticeService.NeedsConfirmation).OrderBy(n => n.Code, StringComparer.Ordinal))
            {
                var given = req.NoticeConfirmations?.FirstOrDefault(c => string.Equals(c?.Code?.Trim(), n.Code, StringComparison.Ordinal));
                if (given is null) throw PackNoticeService.ConfirmationRequired(n, pack);
                if (given.Version != n.Version) throw PackNoticeService.StaleNotice(n, pack);
            }
        }

        var errors = new Dictionary<string, string[]>();
        var reason = (req.Reason ?? string.Empty).Trim();
        if (reason.Length == 0) errors["reason"] = ["Give a reason for the change."];
        else if (reason.Length > 500) errors["reason"] = ["Keep the reason to 500 characters."];
        if (req.Scope is not ("organization" or "site")) errors["scope"] = ["Choose organization or site."];
        if (!(States.Contains(req.State) || (siteScope && req.State == "inherit"))) errors["state"] = ["Choose on or off."];
        if (siteScope && req.SiteId is null) errors["siteId"] = ["Choose a site."];
        if (errors.Count > 0) throw new ValidationException(errors);

        // Run 12 R1b (A1 concurrency, SAF-12 / SAF-13): two switch changes of one pack and scope wait for each other (the second then sees the
        // first one's row: no second row, no second audit), before the open rows are locked
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"wrenchwell.packswitch:{db.ScopeOrgId}:{packId}:{siteId}"}, 0))", ct);
        // Run 9 R7 (PEN-52-AC7): the open switch rows of the pack (organization and this site) are locked before the decision
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM app.pack_switch WHERE pack_id = {packId} AND effective_to IS NULL AND (site_id IS NULL OR site_id = {siteId}) FOR UPDATE", ct);
        var current = await db.Set<PackSwitch>().SingleOrDefaultAsync(s => s.PackId == packId && s.SiteId == siteId && s.EffectiveTo == null, ct);
        if (current is not null) await db.Entry(current).ReloadAsync(ct);
        var oldState = current?.State ?? (siteScope ? "inherit" : "off");
        if (oldState != req.State)
        {
            var affected = await SitesLosingAsync(packId, siteId, oldState, req.State, ct);
            if (affected.Count > 0)
            {
                // Run 9 Gate 4 V2 (K718): an external account holding configuration.edit is told the counts of a refused switch, never the items
                var view = await BlockersForAsync(pack, affected, listNone: await ExternalAsync(ct), ct);
                if (view.Counts.Values.Sum() > 0) await RefuseAsync(pack, req, siteName, reason, view, ct);
            }

            var now = clock.UtcNow;
            // Run 9 R7: a second change at the same instant (a stopped clock) still gets a range: ck_pack_switch_range needs effective_to after effective_from
            if (current is not null && now <= current.EffectiveFrom) now = current.EffectiveFrom.AddMilliseconds(1);
            if (current is not null)
            {
                // close first: the partial unique index allows one open row per pack and site
                current.EffectiveTo = now;
                await db.SaveChangesAsync(ct);
            }

            // Run 12 R1b (spec 2.3.6, SAF-14 AC7, F523): a switch-on pins the content version in force there; a later version never moves it, a
            // re-switch-on after a newer version stamps the newer one
            var pinned = req.State == "on" ? await ContentInForceAsync(packId, siteId, ct) : null;
            if (req.State != "inherit")
            {
                db.Add(new PackSwitch
                {
                    Id = Ids.New(), PackId = packId, Scope = siteScope ? "site" : "organization", SiteId = siteId, State = req.State, ChangeReason = reason, EffectiveFrom = now,
                    ContentVersionId = pinned?.Id,
                });
            }

            await db.SaveChangesAsync(ct);
            // SAF-12 AC1 / SAF-13 AC6: the one audit row carries the user (actor), the reason, the site, the family code, the pinned content version
            // and the confirmed notice versions
            var a = await audit.WriteAsync(new AuditEntry(ConfigEvents.PackSwitchChanged, "pack", packId,
                new { pack = pack.Code, scope = req.Scope, site = siteName, state = oldState },
                new
                {
                    pack = pack.Code, family = pack.Code, scope = req.Scope, site = siteName, state = req.State, content_version_id = pinned?.Id, content_version = pinned?.Version,
                    notice_confirmations = notices.OrderBy(n => n.Code, StringComparer.Ordinal).Select(n => new { code = n.Code, version = n.Version }).ToList(),
                }, reason, SiteId: siteId), ct);
            var where = siteScope ? $" for {siteName} (site override)" : " for the organization";
            var what = req.State switch { "on" => "turned on", "off" => "turned off", _ => "site override removed" };
            await changes.RecordAsync(ConfigItemTypes.PackSwitch, packId, $"{pack.Name} pack {what}{where}", reason, a, ct);
            // Run 9 R2 (D1, K511): the pack's registered content becomes tenant rows of the organization, in this unit of work
            if (req.State == "on") foreach (var o in observers) await o.OnSwitchedOnAsync(packId, pack.Code, siteId, now, ct);
        }

        return (await ListAsync(ct)).Single(p => p.PackId == packId);
    }

    /// <summary>
    /// Run 12 R1b (spec 2.3.6, L5): the content version of the pack in force on the local date of now there (site zone, or the organization's
    /// zone): the latest effective date not after it (a later load on the same date wins); null when no version is in force yet.
    /// </summary>
    private async Task<PackContentVersion?> ContentInForceAsync(Guid packId, Guid? siteId, CancellationToken ct)
    {
        var today = await PackNoticeService.LocalTodayAsync(db, clock, siteId, ct);
        return await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.PackId == packId && v.EffectiveFrom <= today)
            .OrderByDescending(v => v.EffectiveFrom).ThenByDescending(v => v.CreatedAt).ThenByDescending(v => v.Id).FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------ Run 9 R7 switch-off blockers (PEN-52)

    /// <summary>
    /// GET /packs/{id}/switch-blockers?siteId= (T7): the items that would block switching the pack off for the organization (the sites
    /// without their own override) or for one site; nothing changes. Another organization's or an unknown pack id: 404.
    /// </summary>
    public async Task<PackSwitchBlockersView> BlockersAsync(Guid packId, Guid? siteId, CancellationToken ct = default)
    {
        var pack = await db.Set<Pack>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == packId && p.Code != CorePack, ct) ?? throw new NotFoundException("Pack");
        // Run 9 Gate 4 V2 (K718): an external account reads no blocking item of the organization: the preview answers it the unknown-pack 404
        if (await ExternalAsync(ct)) throw new NotFoundException("Pack");
        var sites = await SitesAsync(ct);
        if (siteId is { } s && !sites.ContainsKey(s)) throw new NotFoundException("Site");
        HashSet<Guid> affected;
        if (siteId is { } one) affected = [one];
        else
        {
            var overridden = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.PackId == packId && x.SiteId != null && x.EffectiveTo == null).Select(x => x.SiteId!.Value).ToListAsync(ct);
            affected = [.. sites.Keys.Where(k => !overridden.Contains(k))];
        }

        var view = await BlockersForAsync(pack, affected, listNone: false, ct); // an external account was refused above
        // Run 15 R1 (REC-04, spec Pack D R1 4.2): the notice statements of group switch_off in force, shown before the switch-off is confirmed
        var today = await PackNoticeService.LocalTodayAsync(db, clock, siteId, ct);
        var off = PackNoticeService.InForce(await PackNoticeService.VersionsAsync(db, [packId], ct), today)
            .OrderBy(n => n.Code, StringComparer.Ordinal)
            .SelectMany(n => PackNoticeService.View(n, pack, false).Statements.Where(st => st.Group == SwitchOffGroup)).ToList();
        return view with { OffStatements = off };
    }

    /// <summary>Run 15 R1 (REC-04): the notice statement group shown before a switch-off.</summary>
    public const string SwitchOffGroup = "switch_off";

    /// <summary>
    /// The sites where the change takes the pack out of force (on before, off after): an organization switch-off covers the sites without an
    /// override; a site change covers that site. Switching on, or a change that leaves every site's effective state as it was, covers none.
    /// </summary>
    private async Task<HashSet<Guid>> SitesLosingAsync(Guid packId, Guid? siteId, string oldState, string newState, CancellationToken ct)
    {
        var open = await db.Set<PackSwitch>().AsNoTracking().Where(x => x.PackId == packId && x.EffectiveTo == null).ToListAsync(ct);
        var orgState = open.FirstOrDefault(x => x.SiteId == null)?.State;
        if (siteId is { } site)
        {
            var before = Effective(orgState, oldState == "inherit" ? null : oldState);
            var after = Effective(orgState, newState == "inherit" ? null : newState);
            return before && !after ? [site] : [];
        }

        if (!(Effective(oldState, null) && !Effective(newState, null))) return [];
        var overridden = open.Where(x => x.SiteId != null).Select(x => x.SiteId!.Value).ToHashSet();
        return [.. (await SitesAsync(ct)).Keys.Where(k => !overridden.Contains(k))];
    }

    private async Task<PackSwitchBlockersView> BlockersForAsync(Pack pack, IReadOnlySet<Guid> sites, bool listNone, CancellationToken ct)
    {
        var found = new List<PackSwitchBlockItem>();
        foreach (var b in blockers) found.AddRange(await b.FindAsync(pack.Code, sites.Count == 1 ? sites.First() : null, ct));
        var items = found.Where(i => sites.Contains(i.SiteId)).OrderBy(i => Array.IndexOf(PackBlockKinds.All, i.Kind)).ThenBy(i => i.Since).ThenBy(i => i.RecordId).ToList();
        var counts = PackBlockKinds.All.ToDictionary(k => k, k => items.Count(i => i.Kind == k), StringComparer.Ordinal);
        var visible = await VisibleSitesAsync(ct);
        var atVisibleSites = items.Where(i => visible is null || visible.Contains(i.SiteId)).ToList();
        // Run 9 Gate 4 V2 (K718, K717): an item of a record type hidden from the caller (a pack record type's visible_only rule, the hold rule) is
        // counted, never listed; an external account gets no item listed at all
        // Review R1-7: no external-account query here: the preview answers an external account 404 before this point, and the switch passes
        // listNone when its caller holds an external account (counted, never listed)
        var hiddenTypes = await visibility.HiddenTypesAsync(ct);
        List<PackSwitchBlockItem> shown = listNone ? [] : atVisibleSites.Where(i => !hiddenTypes.Contains(i.RecordType)).ToList();
        var hiddenBySite = items.Count - atVisibleSites.Count;
        var hiddenAtVisibleSites = atVisibleSites.Count - shown.Count;
        var message = BlockedMessage(pack.Name, counts[PackBlockKinds.OpenPermit], counts[PackBlockKinds.OpenRegulatedClock], counts[PackBlockKinds.PendingSignature],
            counts[PackBlockKinds.OpenHold], counts[PackBlockKinds.OpenRegulatedRecord], counts[PackBlockKinds.OpenReviewTask]);
        if (hiddenBySite > 0) message += $" {hiddenBySite} more at sites you cannot see.";
        if (hiddenAtVisibleSites > 0) message += $" {hiddenAtVisibleSites} more you cannot see.";
        return new PackSwitchBlockersView(items.Count == 0 ? string.Empty : message, counts,
            [.. shown.Take(ListedMax).Select(i => new PackSwitchBlockItemView(i.Kind, i.RecordType, i.RecordId, i.Label, i.SiteId, i.Since))], shown.Count > ListedMax,
            hiddenBySite + hiddenAtVisibleSites);
    }

    /// <summary>Run 9 Gate 4 V2: whether the caller is a person holding an external account (sign-only or external read, any status).</summary>
    private async Task<bool> ExternalAsync(CancellationToken ct) =>
        actor.ActorKind == ActorKind.User && await db.Set<ExternalAccount>().AsNoTracking().AnyAsync(a => a.UserId == actor.ActorId, ct);

    /// <summary>The sites whose items the caller may see listed (configuration.view there); null = every site (a system job or an all-sites grant).</summary>
    private async Task<IReadOnlySet<Guid>?> VisibleSitesAsync(CancellationToken ct)
    {
        if (!ActorKinds.IsEvaluated(actor.ActorKind)) return null;
        var granted = await access.ForUserAsync(actor.ActorId, null, ct);
        var set = granted.SitesFor($"{Areas.Configuration}.{Actions.View}");
        if (set is null) return new HashSet<Guid>();
        return set.AllSites ? null : set.SiteIds;
    }

    /// <summary>PEN-52-AC5: config.pack_switch.blocked committed in its own unit of work (counts and the reason), then the 409 with the body.</summary>
    private async Task RefuseAsync(Pack pack, SetPackSwitch req, string? siteName, string reason, PackSwitchBlockersView view, CancellationToken ct)
    {
        var siteId = req.Scope == "site" ? req.SiteId : null;
        await side.RunAsync(async sp => await sp.GetRequiredService<IAuditWriter>().WriteAsync(new AuditEntry(ConfigEvents.PackSwitchBlocked, "pack", pack.Id, null,
            new Dictionary<string, object?>
            {
                ["pack"] = pack.Code, ["scope"] = req.Scope, ["site"] = siteName, ["state"] = req.State, ["counts"] = view.Counts, ["hidden_count"] = view.HiddenCount,
                ["listed"] = view.Items.Count,
            }, reason, SiteId: siteId), ct), ct);
        // Run 12 R1b (SAF-13 AC3, F559): the PEN-52 sentence stays exact; that records are kept is said in its own field
        throw new CodedException(409, PackSwitchCodes.Blocked, view.Message, new Dictionary<string, object?>
        {
            ["message"] = view.Message, ["counts"] = view.Counts, ["items"] = view.Items, ["truncated"] = view.Truncated, ["records_kept"] = PackSwitchTexts.RecordsKept,
        });
    }

    /// <summary>PEN-52-AC1 (U3): the refusal sentence, plural and singular nouns, kinds with zero items left out.</summary>
    public static string BlockedMessage(string packName, int openPermits, int openRegulatedClocks, int pendingSignatures, int openHolds) =>
        BlockedMessage(packName, openPermits, openRegulatedClocks, pendingSignatures, openHolds, 0);

    /// <summary>Run 13b R3 (HCF-51): the refusal sentence with the open regulated records (an overload; the five-count form is kept).</summary>
    public static string BlockedMessage(string packName, int openPermits, int openRegulatedClocks, int pendingSignatures, int openHolds, int openRegulatedRecords) =>
        BlockedMessage(packName, openPermits, openRegulatedClocks, pendingSignatures, openHolds, openRegulatedRecords, 0);

    /// <summary>Run 15 F1713 (FDA-57, PD29): the refusal sentence with the open review tasks (an overload; the six-count form is kept).</summary>
    public static string BlockedMessage(string packName, int openPermits, int openRegulatedClocks, int pendingSignatures, int openHolds, int openRegulatedRecords,
        int openReviewTasks)
    {
        static string Part(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        var parts = new List<string>();
        if (openPermits > 0) parts.Add(Part(openPermits, "open permit", "open permits"));
        if (openRegulatedClocks > 0) parts.Add(Part(openRegulatedClocks, "open regulated clock", "open regulated clocks"));
        if (pendingSignatures > 0) parts.Add(Part(pendingSignatures, "pending signature", "pending signatures"));
        if (openHolds > 0) parts.Add(Part(openHolds, "open hold", "open holds"));
        if (openRegulatedRecords > 0) parts.Add(Part(openRegulatedRecords, "open regulated record", "open regulated records")); // Run 13b R3 (HCF-51)
        if (openReviewTasks > 0) parts.Add(Part(openReviewTasks, "open review task", "open review tasks")); // Run 15 F1713 (FDA-57)
        return $"Cannot switch off {packName}: {string.Join(", ", parts)}. Close or reassign them first.";
    }

    /// <summary>Whether a pack is in force at a site (no site: the organization switch). Run 9 R3-FIX2 R3d-5: one rule, in <see cref="ActiveAsync"/>.</summary>
    public async Task<bool> IsActiveAsync(string packCode, Guid? siteId, CancellationToken ct = default) =>
        (await ActiveAsync([packCode], siteId, ct)).Contains(packCode);

    /// <summary>
    /// Run 9 R3-FIX X6: the packs of <paramref name="packCodes"/> in force at the site, in one query: the core pack always; otherwise the site
    /// override wins over the organization switch (<see cref="Effective"/>); an unknown code is not in force.
    /// </summary>
    public async Task<IReadOnlySet<string>> ActiveAsync(IReadOnlyCollection<string> packCodes, Guid? siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packCodes);
        var codes = packCodes.Distinct(StringComparer.Ordinal).ToList();
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (codes.Remove(CorePack)) result.Add(CorePack);
        if (codes.Count == 0) return result;
        var rows = await (from s in db.Set<PackSwitch>()
                          join p in db.Set<Pack>() on s.PackId equals p.Id
                          where codes.Contains(p.Code) && s.EffectiveTo == null && (s.SiteId == null || s.SiteId == siteId)
                          select new { p.Code, s.SiteId, s.State }).ToListAsync(ct);
        foreach (var code in codes)
        {
            var mine = rows.Where(r => r.Code == code).ToList();
            if (Effective(mine.FirstOrDefault(r => r.SiteId == null)?.State, siteId is null ? null : mine.FirstOrDefault(r => r.SiteId == siteId)?.State)) result.Add(code);
        }

        return result;
    }

    /// <summary>PLT-12 AC1/AC2: the site override wins; otherwise the organization switch; no switch at all is off.</summary>
    public static bool Effective(string? organizationState, string? siteOverride) => (siteOverride ?? organizationState) == "on";

    public async Task<IReadOnlyList<PackCatalogEntry>> ContentAsync(CancellationToken ct = default)
    {
        var packs = await db.Set<Pack>().OrderBy(p => p.Code != CorePack).ThenBy(p => p.Name).ToListAsync(ct);
        var versions = await db.Set<PackContentVersion>().OrderByDescending(v => v.EffectiveFrom).ToListAsync(ct);
        // Run 12 R1b (spec 5, 6; SAF-14 AC2, AC7): the hash prefix of each loaded file and the key id of a signed import (stored with the content)
        var marks = (await db.Database.SqlQuery<ContentMark>($"""
            SELECT id AS "Id", content_sha256 AS "Sha", content ->> 'signed_key_id' AS "KeyId", content ->> 'contentStatus' AS "Status", content ->> 'unverifiedReason' AS "Reason"
            FROM platform.pack_content_version
            """).ToListAsync(ct)).ToDictionary(m => m.Id);
        var flags = await db.Set<PackFlagDefinition>().Where(f => f.Active).OrderBy(f => f.Name).ToListAsync(ct);
        var orgOn = await db.Set<PackSwitch>().Where(s => s.EffectiveTo == null && s.SiteId == null && s.State == "on").Select(s => s.PackId).ToListAsync(ct);
        // PLT-37 AC7 (R6d): the loaded content itself, read only: the approved rule sets with their values and citations;
        // the platform rule sets (no owning pack) are the core content; other packs show only the sets they own
        var sets = await db.Set<RuleSet>().Where(s => s.OrgId == null && s.Status == "approved").OrderBy(s => s.Name).ThenByDescending(s => s.Version).ToListAsync(ct);
        var setIds = sets.Select(s => s.Id).ToList();
        var values = await db.Set<RuleValue>().Where(v => setIds.Contains(v.RuleSetId)).OrderBy(v => v.RuleKey).ThenBy(v => v.EffectiveFrom).ToListAsync(ct);
        var corePackId = packs.FirstOrDefault(p => p.Code == CorePack)?.Id;
        List<PackRuleSetView> RuleSetsOf(Guid packId) => sets.Where(s => s.OwnerPackId == packId || (s.OwnerPackId == null && packId == corePackId))
            .Select(s => new PackRuleSetView(s.Name, s.Version, s.SourceCitation, s.EffectiveFrom, s.EffectiveTo,
                values.Where(v => v.RuleSetId == s.Id).Select(v => new PackRuleValueView(v.RuleKey, ValueText(v), v.Unit, v.Citation ?? s.SourceCitation, v.EffectiveFrom, v.EffectiveTo)).ToList()))
            .ToList();
        return packs.Select(p => new PackCatalogEntry(p.Id, p.Code, p.Name, p.InstalledVersion, p.Code == CorePack || orgOn.Contains(p.Id),
            versions.Where(v => v.PackId == p.Id).Select(v => new PackContentVersionView(v.Id, v.Version, v.SourceCitation, v.EffectiveFrom, v.EffectiveTo, v.ReleasedOn, v.Status, v.ContentsSummary,
                marks.TryGetValue(v.Id, out var m) && m.Sha is { } sha ? sha[..12] : null, marks.TryGetValue(v.Id, out var k) ? k.KeyId : null,
                marks.TryGetValue(v.Id, out var st) ? st.Status : null, marks.TryGetValue(v.Id, out var rs) ? rs.Reason : null)).ToList(),
            flags.Where(f => f.PackId == p.Id).Select(f => new PackFlagView(f.Code, f.Name, f.Meaning, f.SourceCitation)).ToList(), RuleSetsOf(p.Id))).ToList();
    }

    private sealed class ContentMark
    {
        public Guid Id { get; set; }

        public string? Sha { get; set; }

        public string? KeyId { get; set; }

        public string? Status { get; set; }

        public string? Reason { get; set; }
    }

    private static string ValueText(RuleValue v) => v.ValueKind switch
    {
        "number" => v.ValueNumber is { } n ? n.ToString("0.########", System.Globalization.CultureInfo.InvariantCulture) : string.Empty,
        "bool" => v.ValueBool is { } b ? (b ? "yes" : "no") : string.Empty,
        "date" => v.ValueDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        "json" => v.ValueJson ?? string.Empty,
        _ => v.ValueText ?? string.Empty,
    };

    private async Task<Dictionary<Guid, string>> SitesAsync(CancellationToken ct) =>
        await (from s in db.Set<Site>() join n in db.Set<LocationNode>() on s.Id equals n.Id orderby n.NameNormalized select new { s.Id, n.Name })
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

    private static PackSwitchView View(Pack p, List<PackSwitch> switches, Dictionary<Guid, string> sites, bool hasContent, Dictionary<Guid, string> names)
    {
        var org = switches.FirstOrDefault(s => s.PackId == p.Id && s.SiteId == null);
        var siteStates = sites.Select(kv =>
        {
            var row = switches.FirstOrDefault(s => s.PackId == p.Id && s.SiteId == kv.Key);
            return new PackSiteState(kv.Key, kv.Value, row?.State, Effective(org?.State, row?.State), row?.ChangeReason, row?.EffectiveFrom); // Run 12 R1b: why and when
        }).ToList();
        var last = switches.Where(s => s.PackId == p.Id).OrderByDescending(s => s.EffectiveFrom).FirstOrDefault();
        return new PackSwitchView(p.Id, p.Code, p.Name, org?.State ?? "off", org?.ChangeReason, last?.EffectiveFrom,
            last is null ? null : names.GetValueOrDefault(last.CreatedBy, SystemActor.Name), hasContent, siteStates);
    }
}
