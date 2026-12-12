using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 12 R2c (SAF-53 board; SAF-49 review list; Addendum S17 (k) (l), S18, S25, S37; forks F526, F544, F684; the F531-like site scoping): the
/// permit board and the program review list. Both read the caller's sites only: a site filter outside them (another organization's site, an
/// unknown id or a site the caller cannot see) answers the same 404 as an unknown permit. Times are UTC plus site-local text ("h:mm AM CDT");
/// minutes left are read against the database clock (the clock of issued_at and expires_at, K749). Open = pending, current and
/// expired-not-cancelled (S37).
/// </summary>
public sealed class PermitBoardService(AppDbContext db, WorkAccess access, IRecordVisibility visibility)
{
    private const int PageSize = 100;
    private const int RankPending = 2;     // board order: past end 0, open 1, pending 2 (F695)

    private static readonly string[] OpenStatuses = [R5Values.PermitPending, SignatureValues.PermitCurrent, SignatureValues.PermitExpired];

    // ------------------------------------------------------------------------------------------------ board (SAF-53)

    /// <summary>
    /// GET /permits: the open permits of the caller's sites (work_orders.view), filtered by site, status, template and subject kind
    /// (work_order, asset, location_node). Past the end first (most overdue first), then the least time left, then pending (oldest first).
    /// </summary>
    public async Task<PermitBoardPage> BoardAsync(Guid? siteId, string? status, Guid? templateId, string? subjectKind, string? cursor, CancellationToken ct = default)
    {
        var sites = await ScopeAsync(Areas.WorkOrders, siteId, ct);
        var statusFilter = WorkOrderService.Clean(status);
        var kindFilter = WorkOrderService.Clean(subjectKind);
        var q = from p in db.Set<WorkOrderPermit>().AsNoTracking()
                join w0 in db.Set<WorkOrder>().AsNoTracking() on p.WorkOrderId equals w0.Id into orders
                from w in orders.DefaultIfEmpty()
                where OpenStatuses.Contains(p.Status)
                select new { P = p, Site = w != null ? (Guid?)w.SiteId : p.SiteId, OrderNumber = w != null ? w.Number : null, OrderTitle = w != null ? w.Title : null };
        if (sites is not null) q = q.Where(x => x.Site != null && sites.Contains(x.Site.Value));
        if (statusFilter is not null) q = q.Where(x => x.P.Status == statusFilter);
        if (templateId is { } tid) q = q.Where(x => x.P.PermitTemplateId == tid);
        q = kindFilter switch
        {
            null => q,
            "work_order" => q.Where(x => x.P.WorkOrderId != null),
            _ => q.Where(x => x.P.WorkOrderId == null && x.P.SubjectKind == kindFilter),
        };
        // Run 12 RF (r2 item 4): ordered in SQL (rank, then the end time except for pending, then created and id) and paged in SQL, so no permit
        // beyond a read cap is dropped; the rank is judged on the database clock (the clock of expires_at)
        var now = await DbClock.NowAsync(db, ct);
        var offset = cursor is not null && int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var o) && o >= 0 ? o : 0;
        var ranked = q.Select(x => new
        {
            x.P, x.Site, x.OrderNumber, x.OrderTitle,
            Rank = x.P.Status == SignatureValues.PermitExpired || (x.P.Status == SignatureValues.PermitCurrent && x.P.ExpiresAt != null && x.P.ExpiresAt <= now) ? 0
                : x.P.Status == R5Values.PermitPending ? RankPending : 1,
        });
        var read = await ranked.OrderBy(x => x.Rank).ThenBy(x => x.Rank == RankPending ? null : x.P.ExpiresAt).ThenBy(x => x.P.CreatedAt).ThenBy(x => x.P.Id)
            .Skip(offset).Take(PageSize + 1).ToListAsync(ct);
        var rows = read.Take(PageSize).ToList();
        var permits = rows.Select(r => r.P).ToList();
        var ids = permits.Select(p => p.Id).ToList();
        var templates = await TemplatesAsync(permits, ct);
        var versions = await VersionsAsync(permits, ct);
        var zones = await ZonesAsync([.. rows.Select(r => r.Site).OfType<Guid>().Distinct()], ct);
        var subjects = await SubjectNamesAsync(permits, ct);
        var slotOne = await db.Set<RecordSignature>().AsNoTracking().Where(s => s.WorkOrderPermitId != null && ids.Contains(s.WorkOrderPermitId!.Value) && s.SlotNo == 1)
            .Select(s => new { s.WorkOrderPermitId, s.SignerUserId }).ToListAsync(ct);
        var entries = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => ids.Contains(e.WorkOrderPermitId))
            .Select(e => new { e.Id, e.WorkOrderPermitId, e.FieldKey, e.SupersedesEntryId }).ToListAsync(ct);
        var children = await (from l in db.Set<PermitLink>().AsNoTracking()
                              join c in db.Set<WorkOrderPermit>().AsNoTracking() on l.TargetPermitId equals c.Id
                              where l.LinkKind == PermitR12Values.DependsOn && l.EndedAt == null && ids.Contains(l.PermitId) && c.Status != SignatureValues.PermitCancelled
                              select l.PermitId).ToListAsync(ct);
        var parentsCancelled = await (from l in db.Set<PermitLink>().AsNoTracking()
                                      join parent in db.Set<WorkOrderPermit>().AsNoTracking() on l.PermitId equals parent.Id
                                      where l.LinkKind == PermitR12Values.DependsOn && l.EndedAt == null && l.TargetPermitId != null && ids.Contains(l.TargetPermitId!.Value)
                                            && parent.Status == SignatureValues.PermitCancelled
                                      select l.TargetPermitId!.Value).ToListAsync(ct);

        // Run 12 RF (r2 item 9): the per-row lists grouped by permit id once (no scan per row)
        var signerOf = slotOne.GroupBy(s => s.WorkOrderPermitId!.Value).ToDictionary(g => g.Key, g => (Guid?)g.First().SignerUserId);
        var entriesOf = entries.ToLookup(e => e.WorkOrderPermitId);
        var superseded = entries.Where(e => e.SupersedesEntryId != null).Select(e => e.SupersedesEntryId!.Value).ToHashSet();
        var openChildrenOf = children.GroupBy(c => c).ToDictionary(g => g.Key, g => g.Count());
        var parentCancelled = parentsCancelled.ToHashSet();
        var supervisors = new Dictionary<Guid, Guid?>();
        foreach (var p in permits)
        {
            var signed = signerOf.GetValueOrDefault(p.Id);
            Guid? named = null;
            var version = p.PermitTemplateVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            if (signed is null && version is not null && PermitRules.Slots(version).FirstOrDefault(s => s.SlotNo == 1)?.SignerField is { } field
                && PermitR12Rules.TryPerson(PermitR12Rules.Text(PermitRules.ParseValues(p.FieldValues)?[field]), out var user))
                named = user;
            supervisors[p.Id] = signed ?? named;
        }

        var people = supervisors.Values.OfType<Guid>().Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);

        var page = new List<PermitBoardRow>();
        foreach (var r in rows)
        {
            var p = r.P;
            var t = templates.GetValueOrDefault(p.PermitTemplateId);
            var v = p.PermitTemplateVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            var zone = r.Site is { } s ? zones.GetValueOrDefault(s) : null;
            int? left = p.ExpiresAt is { } e ? (int)Math.Floor((e - now).TotalMinutes) : null;
            var pastEnd = r.Rank == 0;
            var countFields = PermitRules.Fields(v).Where(f => f.CountsEntrants == true && f.Key is not null).Select(f => f.Key!).ToHashSet(StringComparer.Ordinal);
            int? entrants = countFields.Count == 0 ? null
                : entriesOf[p.Id].Count(en => countFields.Contains(en.FieldKey) && !superseded.Contains(en.Id));
            var state = p.Status == R5Values.PermitPending ? PermitBoardStates.Pending
                : pastEnd ? PermitBoardStates.PastEndNotCancelled
                : parentCancelled.Contains(p.Id) ? PermitBoardStates.ParentCancelledChildOpen
                : left is { } l && v is { ReminderLeadMinutes.Length: > 0 } && l <= v.ReminderLeadMinutes.Max() ? PermitBoardStates.Expiring
                : PermitBoardStates.Current;
            var (kind, subjectId, subjectName) = p.WorkOrderId is { } wid
                ? ("work_order", (Guid?)wid, r.OrderNumber is null ? null : $"{r.OrderNumber} {r.OrderTitle}".Trim())
                : (p.SubjectKind, p.SubjectId, p.SubjectId is { } sid ? subjects.GetValueOrDefault(sid) : null);
            var supervisor = supervisors.GetValueOrDefault(p.Id);
            page.Add(new PermitBoardRow(p.Id, p.PermitNumber, p.PermitTemplateId, t?.Name ?? string.Empty, t?.PackTemplateCode, v?.VersionNo, kind, subjectId, subjectName,
                p.WorkOrderId, r.Site ?? Guid.Empty, supervisor, supervisor is { } sup ? names.GetValueOrDefault(sup) : null, p.Status, state, p.IssuedAt, p.ExpiresAt,
                p.ExpiresAt is { } ex && zone is not null ? PermitRules.LocalTimeText(ex, zone) : null, left, entrants, openChildrenOf.GetValueOrDefault(p.Id)));
        }

        var next = read.Count > PageSize ? (offset + PageSize).ToString(CultureInfo.InvariantCulture) : null;
        return new PermitBoardPage(page, next);
    }

    // ------------------------------------------------------------------------------------------------ program review list (SAF-49)

    /// <summary>
    /// GET /permits/review-list (reports.view, the caller's sites): the issued permits of templates whose version has program_review_months,
    /// filtered by site, template, the site-local issue day (from, to) and needsReview (not linked by a CLOSED permit_program_review record).
    /// ListedBecause problems (problems_noted entries) or by_date; ReviewedIn* the closed review linking the permit; ReviewDue the site-local
    /// date program_review_months after the first review link of a problem permit (F544), else after the issue.
    /// </summary>
    public async Task<IReadOnlyList<PermitReviewListRow>> ReviewListAsync(Guid? siteId, Guid? templateId, DateOnly? from, DateOnly? to, bool? needsReview,
        CancellationToken ct = default)
    {
        var sites = await ScopeAsync(Areas.Reports, siteId, ct);
        var facts = await ReviewFactsAsync(sites, templateId, ct);
        var people = facts.Select(f => f.Permit.CancelledBy).OfType<Guid>().Distinct().ToList();
        var names = await db.Set<AppUser>().AsNoTracking().Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var siteNames = await db.Set<LocationNode>().AsNoTracking().Where(n => facts.Select(f => f.Site).Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct);
        var subjects = await SubjectNamesAsync([.. facts.Select(f => f.Permit)], ct);
        var incidents = await IncidentReasonsAsync([.. facts.Select(f => f.Permit.Id)], ct);
        var result = new List<PermitReviewListRow>();
        foreach (var f in facts.OrderByDescending(f => f.Permit.IssuedAt).ThenBy(f => f.Permit.Id))
        {
            var issuedDay = Day(f.Permit.IssuedAt!.Value, f.Zone);
            if (from is { } a && issuedDay < a) continue;
            if (to is { } b && issuedDay > b) continue;
            if (needsReview == true && f.Closed is not null) continue;
            if (needsReview == false && f.Closed is null) continue;
            var p = f.Permit;
            var (kind, subjectName) = p.WorkOrderId is not null ? ("work_order", f.OrderNumber) : (p.SubjectKind, p.SubjectId is { } sid ? subjects.GetValueOrDefault(sid) : null);
            var incident = incidents.GetValueOrDefault(p.Id);
            var listed = incident is not null ? PermitR2cValues.ListedIncident : f.Problems.Count > 0 ? PermitR2cValues.ListedProblems : PermitR2cValues.ListedByDate;
            result.Add(new PermitReviewListRow(p.Id, p.PermitNumber, p.PermitTemplateId, f.TemplateName, kind, subjectName, f.Site, siteNames.GetValueOrDefault(f.Site), p.IssuedAt,
                p.CancelledAt, p.CancelledBy is { } cb ? names.GetValueOrDefault(cb) : null, f.Problems.Count > 0, f.Problems.Count > 0 ? string.Join("; ", f.Problems) : null,
                listed, f.Closed?.RecordId, f.Closed?.Title, f.Closed?.ClosedAt is { } closedAt ? Day(closedAt, f.Zone) : null, f.Due, incident));
        }

        return result;
    }

    /// <summary>
    /// Run 12 R6 part B (SAF-66 AC3, F544, F538; D9): the permits a follow-up put on the program review list because of an incident (an
    /// incident-role permit link from a program review record), each with the titles of the incidents linking it that the caller may see (the
    /// incident type not hidden from them by its visibility rule, at their pack_records.view sites). A caller who may see none of them reads the
    /// row as before (problems or by date): the list is no oracle of an incident.
    /// </summary>
    private async Task<Dictionary<Guid, string>> IncidentReasonsAsync(IReadOnlyCollection<Guid> permits, CancellationToken ct)
    {
        if (permits.Count == 0 || (await visibility.HiddenTypesAsync(ct)).Contains(Wrenchwell.Modules.Retention.Contracts.PackR6Values.Incident)) return [];
        var role = Wrenchwell.Modules.Retention.Contracts.PackR6Values.IncidentLinkRole;
        var listed = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                            join r in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals r.Id
                            join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                            where l.LinkKind == Run12SafetyValues.LinkPermit && l.EndedAt == null && l.Role == role && permits.Contains(l.TargetId) && t.Code == PermitR2cValues.ReviewRecordType
                            select l.TargetId).Distinct().ToListAsync(ct);
        if (listed.Count == 0) return [];
        var sites = await access.SitesAsync(Areas.PackRecords, Actions.View, ct);
        var q = from l in db.Set<PackRecordLink>().AsNoTracking()
                join r in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals r.Id
                join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                where l.LinkKind == Run12SafetyValues.LinkPermit && l.EndedAt == null && listed.Contains(l.TargetId)
                      && t.Code == Wrenchwell.Modules.Retention.Contracts.PackR6Values.Incident
                select new { l.TargetId, r.Title, r.SiteId, r.CreatedAt };
        if (sites is not null) q = q.Where(x => sites.Contains(x.SiteId));
        return (await q.OrderBy(x => x.CreatedAt).ToListAsync(ct)).GroupBy(x => x.TargetId)
            .ToDictionary(g => g.Key, g => string.Join("; ", g.Select(x => x.Title).Distinct()));
    }

    /// <summary>One permit of a review template with what the list and the reminder job read.</summary>
    internal sealed record ReviewFact(WorkOrderPermit Permit, Guid Site, string Zone, string TemplateName, string? OrderNumber, int Months, IReadOnlyList<string> Problems,
        ReviewLink? Closed, DateTimeOffset? FirstLinkAt, DateOnly Due);

    internal sealed record ReviewLink(Guid RecordId, string Title, DateTimeOffset? ClosedAt);

    /// <summary>The issued permits of templates whose version has program_review_months at <paramref name="sites"/> (null: every site).</summary>
    internal async Task<List<ReviewFact>> ReviewFactsAsync(IReadOnlyCollection<Guid>? sites, Guid? templateId, CancellationToken ct)
    {
        var q = from p in db.Set<WorkOrderPermit>().AsNoTracking()
                join v in db.Set<PermitTemplateVersion>().AsNoTracking() on p.PermitTemplateVersionId equals v.Id
                join t in db.Set<PermitTemplate>().AsNoTracking() on p.PermitTemplateId equals t.Id
                join w0 in db.Set<WorkOrder>().AsNoTracking() on p.WorkOrderId equals w0.Id into orders
                from w in orders.DefaultIfEmpty()
                where v.ProgramReviewMonths != null && p.IssuedAt != null
                select new { P = p, Months = v.ProgramReviewMonths!.Value, t.Name, Site = w != null ? (Guid?)w.SiteId : p.SiteId, Number = w != null ? w.Number : null };
        if (templateId is { } tid) q = q.Where(x => x.P.PermitTemplateId == tid);
        if (sites is not null) q = q.Where(x => x.Site != null && sites.Contains(x.Site.Value));
        // Run 12 RF (r2 item 4): no cap (the sweep and the list consider every permit of a review template), read in a stable order
        var rows = await q.OrderByDescending(x => x.P.IssuedAt).ThenBy(x => x.P.Id).ToListAsync(ct);
        var ids = rows.Select(r => r.P.Id).ToList();
        var problems = await db.Set<PermitFieldEntry>().AsNoTracking().Where(e => ids.Contains(e.WorkOrderPermitId) && e.FieldKey == PermitR2cValues.ProblemsField)
            .OrderBy(e => e.EntrySeq).Select(e => new { e.WorkOrderPermitId, e.Value }).ToListAsync(ct);
        var links = await (from l in db.Set<PackRecordLink>().AsNoTracking()
                           join r in db.Set<PackRecord>().AsNoTracking() on l.PackRecordId equals r.Id
                           join t in db.Set<RecordType>().AsNoTracking() on r.RecordTypeId equals t.Id
                           where l.LinkKind == Run12SafetyValues.LinkPermit && l.EndedAt == null && ids.Contains(l.TargetId) && t.Code == PermitR2cValues.ReviewRecordType
                           select new { l.TargetId, l.CreatedAt, r.Id, r.Title, r.ClosedAt }).ToListAsync(ct);
        var zones = await ZonesAsync([.. rows.Select(r => r.Site).OfType<Guid>().Distinct()], ct);
        // Run 12 RF (r2 item 9): the per-row lists grouped by permit id once
        var problemsOf = problems.ToLookup(e => e.WorkOrderPermitId);
        var linksOf = links.ToLookup(l => l.TargetId);
        var facts = new List<ReviewFact>();
        foreach (var r in rows)
        {
            if (r.Site is not { } site || zones.GetValueOrDefault(site) is not { } zone) continue;
            var mine = problemsOf[r.P.Id].Select(e => PermitR12Rules.Text(JsonNode.Parse(e.Value))).OfType<string>().ToList();
            var linked = linksOf[r.P.Id].ToList();
            var closed = linked.Where(l => l.ClosedAt != null).OrderByDescending(l => l.ClosedAt).Select(l => new ReviewLink(l.Id, l.Title, l.ClosedAt)).FirstOrDefault();
            DateTimeOffset? firstLink = linked.Count == 0 ? null : linked.Min(l => l.CreatedAt);
            var baseAt = mine.Count > 0 && firstLink is { } fl ? fl : r.P.IssuedAt!.Value;
            facts.Add(new ReviewFact(r.P, site, zone, r.Name, r.Number, r.Months, mine, closed, firstLink, Day(baseAt, zone).AddMonths(r.Months)));
        }

        return facts;
    }

    /// <summary>
    /// Run 12 R2c (F534, S28): the open permits of the orders' safety closures with their offline data (the mobile feed). The orders are the
    /// caller's (the feed reads only the orders it may view); a permit of the closure is display data for the device gate.
    /// </summary>
    /// <remarks>
    /// Run 12 Gate 4 (CSE-33): a closure permit at a site the caller cannot see (work_orders.view at the permit's own site) is not carried; the
    /// server start gate is unchanged (it counts a linked permit only at the order's own site, H6).
    /// </remarks>
    public async Task<Dictionary<Guid, List<PermitClosureItem>>> ClosureAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken ct = default)
    {
        var items = await PermitClosure.OpenItemsAsync(db, orderIds, ct);
        var ids = items.Values.SelectMany(l => l).Select(i => i.PermitId).Distinct().ToList();
        if (ids.Count == 0) return items;
        var permits = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        var visible = await PermitSiteVisibility.VisibleIdsAsync(db, access, permits, ct);
        return items.ToDictionary(kv => kv.Key, kv => kv.Value.Where(i => visible.Contains(i.PermitId)).ToList());
    }

    // ------------------------------------------------------------------------------------------------ helpers

    /// <summary>The sites of the caller for area.view; a site filter outside them (or not a site of the organization) is the unknown-permit 404.</summary>
    private async Task<IReadOnlyCollection<Guid>?> ScopeAsync(string area, Guid? siteId, CancellationToken ct)
    {
        var sites = await access.SitesAsync(area, Actions.View, ct);
        if (siteId is not { } s) return sites;
        if ((sites is not null && !sites.Contains(s)) || !await db.Set<Site>().AsNoTracking().AnyAsync(x => x.Id == s, ct)) throw new NotFoundException(PermitService.Entity);
        return [s];
    }

    private async Task<Dictionary<Guid, PermitTemplate>> TemplatesAsync(IReadOnlyCollection<WorkOrderPermit> permits, CancellationToken ct)
    {
        var ids = permits.Select(p => p.PermitTemplateId).Distinct().ToList();
        return await db.Set<PermitTemplate>().AsNoTracking().Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
    }

    private async Task<Dictionary<Guid, PermitTemplateVersion>> VersionsAsync(IReadOnlyCollection<WorkOrderPermit> permits, CancellationToken ct)
    {
        var ids = permits.Where(p => p.PermitTemplateVersionId != null).Select(p => p.PermitTemplateVersionId!.Value).Distinct().ToList();
        return await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
    }

    private async Task<Dictionary<Guid, string>> ZonesAsync(IReadOnlyCollection<Guid> sites, CancellationToken ct) =>
        await db.Set<Site>().AsNoTracking().Where(s => sites.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.TimeZone, ct);

    private async Task<Dictionary<Guid, string>> SubjectNamesAsync(IReadOnlyCollection<WorkOrderPermit> permits, CancellationToken ct)
    {
        var assets = permits.Where(p => p.SubjectKind == R5Values.SubjectAsset && p.SubjectId != null).Select(p => p.SubjectId!.Value).Distinct().ToList();
        var locations = permits.Where(p => p.SubjectKind == R5Values.SubjectLocation && p.SubjectId != null).Select(p => p.SubjectId!.Value).Distinct().ToList();
        var names = await db.Set<Asset>().AsNoTracking().Where(a => assets.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        foreach (var (id, name) in await db.Set<LocationNode>().AsNoTracking().Where(n => locations.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.Name, ct)) names[id] = name;
        return names;
    }

    internal static DateOnly Day(DateTimeOffset at, string zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, SiteDateMath.ResolveZone(zone)).DateTime);
}

/// <summary>
/// Run 12 R2c (SAF-52, F534, S28): the safety closure of work orders - each order's own permits, the permits linked to it, and the asset and
/// location permits of its assets and location (the asset's location node and the order's location). Every status is returned; the callers
/// pick (the feed: open; the offline start: open at the device's cache time).
/// </summary>
internal static class PermitClosure
{
    public sealed record Member(Guid WorkOrderId, WorkOrderPermit Permit, string SubjectKind);

    public static async Task<List<Member>> ReadAsync(AppDbContext db, IReadOnlyCollection<Guid> orderIds, CancellationToken ct)
    {
        if (orderIds.Count == 0) return [];
        var orders = await db.Set<WorkOrder>().AsNoTracking().Where(w => orderIds.Contains(w.Id)).Select(w => new { w.Id, w.LocationId }).ToListAsync(ct);
        var lines = await db.Set<WorkOrderAsset>().AsNoTracking().Where(a => orderIds.Contains(a.WorkOrderId)).Select(a => new { a.WorkOrderId, a.AssetId }).ToListAsync(ct);
        var assetIds = lines.Select(l => l.AssetId).Distinct().ToList();
        var assetLocations = await db.Set<Asset>().AsNoTracking().Where(a => assetIds.Contains(a.Id)).Select(a => new { a.Id, a.LocationId }).ToListAsync(ct);
        var locationIds = orders.Select(o => o.LocationId).Concat(assetLocations.Select(a => a.LocationId)).Distinct().ToList();
        var own = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => p.WorkOrderId != null && orderIds.Contains(p.WorkOrderId!.Value)).ToListAsync(ct);
        var linkRows = await db.Set<PermitLink>().AsNoTracking().Where(l => l.TargetWorkOrderId != null && orderIds.Contains(l.TargetWorkOrderId!.Value) && l.EndedAt == null)
            .Select(l => new { l.PermitId, Order = l.TargetWorkOrderId!.Value }).ToListAsync(ct);
        var linkedIds = linkRows.Select(l => l.PermitId).Distinct().ToList();
        var linked = await db.Set<WorkOrderPermit>().AsNoTracking().Where(p => linkedIds.Contains(p.Id)).ToListAsync(ct);
        var subject = await db.Set<WorkOrderPermit>().AsNoTracking()
            .Where(p => p.WorkOrderId == null && ((p.SubjectKind == R5Values.SubjectAsset && p.SubjectId != null && assetIds.Contains(p.SubjectId!.Value))
                                                  || (p.SubjectKind == R5Values.SubjectLocation && p.SubjectId != null && locationIds.Contains(p.SubjectId!.Value))))
            .ToListAsync(ct);
        var members = new List<Member>();
        var seen = new HashSet<(Guid, Guid)>();
        void Add(Guid order, WorkOrderPermit p, string kind)
        {
            if (seen.Add((order, p.Id))) members.Add(new Member(order, p, kind));
        }

        foreach (var p in own) Add(p.WorkOrderId!.Value, p, "work_order");
        foreach (var l in linkRows)
        {
            if (linked.FirstOrDefault(p => p.Id == l.PermitId) is { } p) Add(l.Order, p, p.WorkOrderId is not null ? "work_order" : p.SubjectKind ?? "work_order");
        }

        foreach (var o in orders)
        {
            var mineAssets = lines.Where(l => l.WorkOrderId == o.Id).Select(l => l.AssetId).ToHashSet();
            var mineLocations = assetLocations.Where(a => mineAssets.Contains(a.Id)).Select(a => a.LocationId).Append(o.LocationId).ToHashSet();
            foreach (var p in subject)
            {
                if (p.SubjectKind == R5Values.SubjectAsset && mineAssets.Contains(p.SubjectId!.Value)) Add(o.Id, p, R5Values.SubjectAsset);
                else if (p.SubjectKind == R5Values.SubjectLocation && mineLocations.Contains(p.SubjectId!.Value)) Add(o.Id, p, R5Values.SubjectLocation);
            }
        }

        return members;
    }

    /// <summary>The open closure permits of the orders with their template version's offline data (the mobile feed, F534).</summary>
    public static async Task<Dictionary<Guid, List<PermitClosureItem>>> OpenItemsAsync(AppDbContext db, IReadOnlyCollection<Guid> orderIds, CancellationToken ct)
    {
        var members = (await ReadAsync(db, orderIds, ct)).Where(m => m.Permit.Status is R5Values.PermitPending or SignatureValues.PermitCurrent or SignatureValues.PermitExpired).ToList();
        var templateIds = members.Select(m => m.Permit.PermitTemplateId).Distinct().ToList();
        var templates = await db.Set<PermitTemplate>().AsNoTracking().Where(t => templateIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var versionIds = members.Where(m => m.Permit.PermitTemplateVersionId != null).Select(m => m.Permit.PermitTemplateVersionId!.Value).Distinct().ToList();
        var versions = await db.Set<PermitTemplateVersion>().AsNoTracking().Where(v => versionIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        return members.GroupBy(m => m.WorkOrderId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.Permit.CreatedAt).Select(m =>
        {
            var t = templates.GetValueOrDefault(m.Permit.PermitTemplateId);
            var v = m.Permit.PermitTemplateVersionId is { } vid ? versions.GetValueOrDefault(vid) : null;
            return new PermitClosureItem(m.WorkOrderId, m.Permit.Id, m.Permit.PermitNumber, m.Permit.Status, m.Permit.ExpiresAt, t?.PackTemplateCode, v?.HardStop ?? t?.LegallyRequired ?? true,
                v?.OfflineStartAllowed ?? false, v?.OfflineStalenessMinutes, m.SubjectKind);
        }).ToList());
    }
}
