using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// KPI snapshots, trend, live values and recompute (RPT-07, RPT-14; contract section 7; Addendum D5, A3, K281). A snapshot row is append-only:
/// a recompute INSERTS a new row naming the row it supersedes (current = the row no other row supersedes). Snapshots never widen access: a
/// caller without the source verb at every site never reads a tenant roll-up row, the visible site rows are summed instead ("Your sites (n of
/// m)"); a cost KPI without the cost right carries no figure (reasonCode restricted, never 0). No cache layer: every read is a query.
/// </summary>
public sealed class KpiSnapshotService(AppDbContext db, ReportAccess gate, KpiStore store, KpiTargetService targets, IEnumerable<IKpiCalculator> calculators,
    IAuditWriter audit, IClock clock, RuleLookup rules, ILogger<KpiSnapshotService> log)
{
    public const string LateEntry = "late_entry";
    private const int ReasonMin = 5;
    private const int ReasonMax = 300;

    private IKpiCalculator? Calculator(string computeKey) => KpiComputeRegistry.IsComputed(computeKey) ? calculators.FirstOrDefault(c => c.Code == computeKey) : null;

    // ------------------------------------------------------------------------------------------------ trend (scr-kpi-trend)

    public async Task<KpiTrendView> TrendAsync(string code, Guid? siteId, string? periodKind, int? periods, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        return await TileTrendAsync(code, siteId, periodKind, periods, ct);
    }

    /// <summary>
    /// Run 6 R3a (RPT-19, RPT-20): the same trend for a dashboard tile. Dashboards are open to reports.view alone (A11), so the catalog rule
    /// is not applied here; the source verb, the site scope and the cost rule of the viewer still are (ScopeAsync below).
    /// </summary>
    internal async Task<KpiTrendView> TileTrendAsync(string code, Guid? siteId, string? periodKind, int? periods, CancellationToken ct)
    {
        var (d, f) = await store.DefinitionAsync(code, ct);
        var kind = string.IsNullOrWhiteSpace(periodKind) ? Run6ReportingValues.PeriodDay : periodKind.Trim();
        if (!KpiPeriods.IsKind(kind)) throw new ValidationException("periodKind", "Choose day, week or month.");
        var max = await rules.IntAsync(ReportingRules.TrendSet, ReportingRules.TrendMaxPeriods, ct);
        var count = periods ?? await rules.IntAsync(ReportingRules.TrendSet, ReportingRules.TrendPeriods, ct);
        if (count < 1 || count > max)
            throw new CodedException(422, ReportingErrors.TrendPeriodsInvalid, $"A trend shows 1 to {max} periods.", KpiLibraryService.Errors("periods", $"Choose 1 to {max} periods."));

        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && (!sites.ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");
        var today = siteId is { } s1 ? SiteDateMath.Today(clock, sites[s1].TimeZone) : await store.OrgTodayAsync(ct);
        var window = KpiPeriods.Window(kind, today, count);
        var first = window[0];
        var last = window[^1];

        var q = Current().Where(s => s.KpiDefinitionId == d.Id && s.PeriodKind == kind && s.PeriodStart >= first && s.PeriodStart <= last);
        var visible = scope.Sites?.ToList();
        var rollUp = siteId is null && !scope.AllSitesVisible;
        if (siteId is { } only) q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeSite && s.SiteId == only);
        else if (!rollUp) q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeAll);
        else q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeSite && visible!.Contains(s.SiteId!.Value));
        var rows = await q.ToListAsync(ct);

        var versions = await store.VersionsAsync(d.Id, ct);
        var versionNo = versions.ToDictionary(v => v.Id, v => v.VersionNo);
        var restricted = NeedsCost(d, f, versions, today) && !await CostAllowedAsync(scope, siteId, ct);
        var targetRows = rollUp ? new List<KpiTarget>() : await targets.ForTrendAsync(d.Id, siteId, includeOrgWide: true, ct);
        // R1b E2E fix (K296): only targets that apply to some period of the window are returned, so the client never has to decide whether a
        // target outside the window is drawn (the chart draws exactly what the server returns)
        var windowEnd = KpiPeriods.EndOf(kind, last);
        targetRows = [.. targetRows.Where(t => t.EffectiveFrom <= windowEnd && (t.EffectiveTo is null || (t.EffectiveTo >= first && t.EffectiveTo >= t.EffectiveFrom)))]; // K297: empty windows never apply
        var band = await targets.BandAsync(ct);

        var points = new List<KpiTrendPoint>();
        foreach (var start in window)
        {
            var end = KpiPeriods.EndOf(kind, start);
            var own = rows.Where(r => r.PeriodStart == start).ToList();
            var fig = Combine(own, d.Unit);
            var target = KpiTargetService.InForce(targetRows, siteId, end);
            int? vno = own.Count == 0 ? null : own.Select(r => versionNo.GetValueOrDefault(r.KpiDefinitionVersionId)).Max();
            if (restricted)
            {
                points.Add(new KpiTrendPoint(start, end, null, null, null, Run6ReportingValues.ReasonRestricted, vno, fig?.ComputedAt, null, null, null));
                continue;
            }

            var status = d.Direction == Run6ReportingValues.DirectionNone ? null : KpiRag.Status(fig?.Value, target?.Value, target?.Direction, band);
            points.Add(new KpiTrendPoint(start, end, fig?.Value, fig?.Numerator, fig?.Denominator, fig is null ? Run6ReportingValues.ReasonNoData : fig.ReasonCode, vno, fig?.ComputedAt, fig?.Excluded, status, KpiRag.Text(status),
                KpiComputeRegistry.PmAppliedText(fig?.PmCounted, fig?.PmExcluded, fig?.PmVersions))); // L-A2: counts when every row stores them
        }

        var markers = new List<KpiDefinitionMarker>();
        int? previous = null;
        foreach (var p in points.Where(p => p.VersionNo is not null))
        {
            if (p.VersionNo == previous) continue;
            previous = p.VersionNo;
            var v = versions.First(x => x.VersionNo == p.VersionNo);
            markers.Add(new KpiDefinitionMarker(v.VersionNo, v.EffectiveFrom, $"Definition v{v.VersionNo.ToString(CultureInfo.InvariantCulture)} from {v.EffectiveFrom:yyyy-MM-dd}"));
        }

        var label = siteId is { } s2 ? sites[s2].Name
            : scope.AllSitesVisible ? "All sites"
            : $"Your sites ({visible!.Count.ToString(CultureInfo.InvariantCulture)} of {(await gate.OrgSitesAsync(ct)).Count.ToString(CultureInfo.InvariantCulture)})";
        return new KpiTrendView(d.Code, kind, siteId, points.Max(p => p.ComputedAt), points,
            restricted ? [] : [.. targetRows.Select(t => new KpiTrendTarget(t.Value, t.SiteId, t.EffectiveFrom, t.EffectiveTo))], markers, label, restricted,
            markers.Select(m => m.VersionNo).Distinct().Count() > 1);
    }

    /// <summary>
    /// The latest current DAY snapshot of the caller's scope (the KPI list's "latest"): the tenant roll-up row only when the caller sees every
    /// site, else the sum of the visible site rows of the latest day any of them has (the trend rule, F10). A cost KPI without the cost right
    /// carries no figure (reasonCode restricted). Null when there is no snapshot.
    /// </summary>
    public async Task<KpiLatestView?> LatestAsync(KpiDefinition d, DatasetScope scope, IReadOnlyList<KpiDefinitionVersion> versions, CancellationToken ct)
    {
        var q = Current().AsNoTracking().Where(s => s.KpiDefinitionId == d.Id && s.PeriodKind == Run6ReportingValues.PeriodDay);
        var visible = scope.Sites?.ToList();
        if (scope.AllSitesVisible) q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeAll);
        else q = q.Where(s => s.ScopeKind == Run6ReportingValues.ScopeSite && visible!.Contains(s.SiteId!.Value));
        var day = await q.MaxAsync(s => (DateOnly?)s.PeriodStart, ct);
        if (day is not { } start) return null;
        var rows = await q.Where(s => s.PeriodStart == start).ToListAsync(ct);
        var fig = Combine(rows, d.Unit);
        if (fig is null) return null;
        var vno = rows.Select(r => versions.FirstOrDefault(v => v.Id == r.KpiDefinitionVersionId)?.VersionNo ?? 0).Max();
        var label = scope.AllSitesVisible ? "All sites"
            : $"Your sites ({visible!.Count.ToString(CultureInfo.InvariantCulture)} of {(await gate.OrgSitesAsync(ct)).Count.ToString(CultureInfo.InvariantCulture)})";
        var end = KpiPeriods.EndOf(Run6ReportingValues.PeriodDay, start);
        // RPT-08 AC6: the excluded counts and the line are the SERVER's; AC4: a roll-up of rows under different versions says so
        var mixed = rows.Select(r => r.KpiDefinitionVersionId).Distinct().Count() > 1;
        var needsCost = KpiComputeRegistry.Find(d.ComputeKey) is { } formula ? NeedsCost(d, formula, versions, end) : d.NeedsCost;
        return needsCost && !scope.CostAllowed
            ? new KpiLatestView(null, Run6ReportingValues.ReasonRestricted, start, end, fig.ComputedAt, vno, label, fig.Excluded, KpiExclusions.Text(fig.Excluded), mixed)
            : new KpiLatestView(fig.Value, fig.Value is null ? fig.ReasonCode ?? Run6ReportingValues.ReasonNoData : null, start, end, fig.ComputedAt, vno, label, fig.Excluded,
                KpiExclusions.Text(fig.Excluded), mixed);
    }

    // ------------------------------------------------------------------------------------------------ live (the open period)

    public async Task<KpiLiveView> LiveAsync(string code, Guid? siteId, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var (d, f) = await store.DefinitionAsync(code, ct);
        var calc = Calculator(d.ComputeKey) ?? throw NotComputed();
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && (!sites.ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");
        var targetSites = siteId is { } one ? new List<KpiSite> { sites[one] } : sites.Values.Where(s => scope.Covers(s.Id)).ToList();
        var versions = await store.VersionsAsync(d.Id, ct);
        var orgToday = await store.OrgTodayAsync(ct);
        var version = KpiStore.InForce(versions, orgToday) ?? throw NotComputed();
        var parameters = store.StoredParameters(f, version);
        var results = new List<KpiResult>();
        var now = clock.UtcNow;
        foreach (var s in targetSites)
        {
            var today = SiteDateMath.Today(clock, s.TimeZone);
            results.Add(await calc.ComputeAsync(s, new KpiMoment(today, null, KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, today), now), parameters, ct));
        }

        // CSE-R6-07: a multi-site bad-actors list is the merged, re-ranked top N of the per-site lists (each site's top N holds every asset of the
        // organization's top N at that site, so the merge is exact), never the sum of each site's count
        var sum = d.ComputeKey == KpiCodes.BadActors && results.Count > 1 ? MergeRanked(results, parameters) : Sum(results, d.Unit);
        var label = siteId is { } s2 ? sites[s2].Name : scope.AllSitesVisible ? "All sites" : $"Your sites ({targetSites.Count.ToString(CultureInfo.InvariantCulture)} of {sites.Count.ToString(CultureInfo.InvariantCulture)})";
        var excluded = sum.ExcludedJson();
        if (KpiCostRule.NeedsCost(d, parameters) && !await CostAllowedAsync(scope, siteId, ct)) // CSE-R6-06: bad actors ranked by cost needs the cost right
            return new KpiLiveView(d.Code, siteId, null, null, null, Run6ReportingValues.ReasonRestricted, version.VersionNo, excluded, label, true, now, KpiExclusions.Text(excluded));
        return new KpiLiveView(d.Code, siteId, sum.Value, sum.Numerator, sum.Denominator, sum.Value is null ? sum.ReasonCode ?? Run6ReportingValues.ReasonNoData : null,
            version.VersionNo, excluded, label, true, now, KpiExclusions.Text(excluded), sum.BreakdownJson(), sum.Items, sum.FailureCount,
            KpiComputeRegistry.PmAppliedText(sum.PmVersions, sum.PmExcluded));
    }

    // ------------------------------------------------------------------------------------------------ recompute (SN2)

    public async Task<KpiSnapshotView> RecomputeAsync(string code, KpiRecomputeBody body, CancellationToken ct)
    {
        var (d, f) = await store.DefinitionAsync(code, ct);
        var reason = KpiLibraryService.Clean(body.Reason);
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason for the recompute ({ReasonMin} to {ReasonMax} characters).",
                KpiLibraryService.Errors("reason", $"Enter {ReasonMin} to {ReasonMax} characters."));
        var kind = body.PeriodKind?.Trim();
        if (!KpiPeriods.IsKind(kind)) throw new ValidationException("periodKind", "Choose day, week or month.");
        if (body.PeriodStart is not { } start || !KpiPeriods.IsAligned(kind!, start))
            throw new ValidationException("periodStart", "Choose the first day of the period (a Monday for a week, the 1st for a month).");
        var calc = Calculator(d.ComputeKey) ?? throw NotComputed();
        // R2_01: a live-only KPI (asset.bad_actors) is never snapshotted, so it is never recomputed (nothing stored, no roll-up)
        if (KpiComputeRegistry.IsLiveOnly(d.ComputeKey))
            throw new CodedException(422, ReportingErrors.KpiLiveOnly, "This KPI is a live list and is never snapshotted, so there is no period to recompute.");
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        var sites = await store.SitesAsync(ct);
        if (body.SiteId is { } sid && (!sites.ContainsKey(sid) || !scope.Covers(sid))) throw new NotFoundException("Site");
        if (body.SiteId is null && !scope.AllSitesVisible)
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, "Recomputing the organization roll-up needs the KPI's source permission at every site.");
        var end = KpiPeriods.EndOf(kind!, start);
        var covered = body.SiteId is { } one ? new List<KpiSite> { sites[one] } : sites.Values.ToList();
        if (covered.Any(s => end >= SiteDateMath.Today(clock, s.TimeZone)) || (body.SiteId is null && end >= await store.OrgTodayAsync(ct)))
            throw new CodedException(422, ReportingErrors.SnapshotPeriodOpen, "This period is still open; it is shown live and can be recomputed once it has ended.");

        var versions = await store.VersionsAsync(d.Id, ct);
        var version = KpiStore.InForce(versions, end) ?? throw NotComputed();
        var parameters = store.StoredParameters(f, version);
        var parts = new List<KpiResult>();
        foreach (var s in covered) parts.Add(await calc.ComputeAsync(s, new KpiMoment(end, KpiPeriods.EndInstant(end, s.TimeZone), start), parameters, ct));
        var result = Sum(parts, d.Unit); // R3-4: a live-only list is refused above, so a recompute only ever sums
        var scopeKind = body.SiteId is null ? Run6ReportingValues.ScopeAll : Run6ReportingValues.ScopeSite;
        var current = await Current().FirstOrDefaultAsync(s => s.KpiDefinitionId == d.Id && s.ScopeKind == scopeKind && s.SiteId == body.SiteId && s.PeriodKind == kind
                                                               && s.PeriodStart == start, ct);
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var row = NewRow(orgId, d, version, scopeKind, body.SiteId, kind!, start, end, result, reason, current?.Id, gate.ActorId);
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("Someone recomputed this period at the same moment. Reload and try again.");
        }

        var restricted = KpiCostRule.NeedsCost(d, parameters) && !await CostAllowedAsync(scope, body.SiteId, ct);
        // R2_07: the site row is audited first, then the roll-up it caused; the audit never carries a cost value the actor may not see (R 2.3)
        await audit.WriteAsync(new AuditEntry(ReportingEvents.SnapshotRecomputed, ReportingEntityTypes.KpiSnapshot, row.Id,
            new { kpi = d.Code, value = restricted ? null : current?.Value, reason_code = current?.ReasonCode, supersedes_id = current?.Id },
            new { kpi = d.Code, scope = scopeKind, site_id = body.SiteId, period_kind = kind, period_start = start, period_end = end, value = restricted ? null : row.Value,
                  reason_code = row.ReasonCode, version_no = version.VersionNo, kind = current is null ? "initial" : "recompute" }, reason, body.SiteId), ct);

        // CSE-R6-10: a site recompute re-runs the organization roll-up of that period (the sum of the current site rows), so the all-sites
        // reader and the per-site reader never see two figures for one period; the roll-up row names the site recompute that caused it
        if (body.SiteId is { } recomputed)
        {
            var because = $"Roll-up after the recompute of {sites[recomputed].Name} for the {kind} from {start:yyyy-MM-dd}";
            because = because.Length > ReasonMax ? because[..ReasonMax] : because;
            var rolled = new List<(KpiSnapshot Row, KpiSnapshot? Current, int VersionNo)>();
            await EnsureRollUpAsync(orgId, d, versions, [.. sites.Values], kind!, start, ct, because, gate.ActorId, rolled);
            // CR_08: the roll-up row is audited like the site row; it covers every site, so a cost KPI's figure is never in its audit payload
            foreach (var (r, prior, vno) in rolled)
            {
                // R3_06: hidden when EITHER the site row's version or the roll-up row's own version needs cost
                var rollVersion = versions.FirstOrDefault(x => x.VersionNo == vno);
                var rollCostHidden = KpiCostRule.NeedsCost(d, parameters) || KpiCostRule.NeedsCost(d, rollVersion is null ? null : store.StoredParameters(f, rollVersion));
                await audit.WriteAsync(new AuditEntry(ReportingEvents.SnapshotRecomputed, ReportingEntityTypes.KpiSnapshot, r.Id,
                    new { kpi = d.Code, value = rollCostHidden ? null : prior?.Value, reason_code = prior?.ReasonCode, supersedes_id = prior?.Id },
                    new { kpi = d.Code, scope = r.ScopeKind, site_id = (Guid?)null, period_kind = kind, period_start = start, period_end = end,
                          value = rollCostHidden ? null : r.Value, reason_code = r.ReasonCode, version_no = vno, kind = prior is null ? "initial" : "recompute",
                          after_site_recompute = recomputed }, because, null), ct);
            }
        }

        return new KpiSnapshotView(row.Id, d.Code, row.ScopeKind, row.SiteId, row.PeriodKind, row.PeriodStart, row.PeriodEnd, restricted ? null : row.Value,
            restricted ? null : row.Numerator, restricted ? null : row.Denominator, restricted ? Run6ReportingValues.ReasonRestricted : row.ReasonCode, version.VersionNo, row.ComputedAt,
            row.ComputeReason, row.SupersedesId, KpiComputeRegistry.PmAppliedText(result.PmVersions, result.PmExcluded));
    }

    // ------------------------------------------------------------------------------------------------ the nightly job (SN1 and the repair pass)

    /// <summary>
    /// One run for the organization in scope (the system actor): per-organization try-lock (a second worker writes nothing); for each KPI with
    /// a calculator and each site, the closed days since the last day snapshot (at most reporting.snapshot.catchup_days; the first run writes the
    /// last closed day only: no back-fill, history starts with the first snapshot), the last closed week and month, then the organization
    /// roll-up rows as the sum of the site rows; idempotent (an existing current row is skipped, an insert conflict writes nothing). The repair
    /// pass recomputes the trailing reporting.snapshot.repair_days days and writes a superseding row (compute_reason late_entry) only when the
    /// figure changed.
    /// </summary>
    public async Task<KpiSnapshotRunResult> RunAsync(CancellationToken ct)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var key = "reporting.kpi_snapshot:" + orgId;
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key}, 0)) AS \"Value\"").FirstAsync(ct)) return new KpiSnapshotRunResult(false, 0, 0);
        var catchup = await rules.IntAsync(ReportingRules.SnapshotSet, ReportingRules.CatchupDays, ct);
        var repairDays = await rules.IntAsync(ReportingRules.SnapshotSet, ReportingRules.RepairDays, ct);
        var sites = (await store.SitesAsync(ct)).Values.ToList();
        if (sites.Count == 0) return new KpiSnapshotRunResult(true, 0, 0);
        var written = 0;
        var repaired = 0;
        foreach (var d in await store.DefinitionsAsync(ct))
        {
            if (Calculator(d.ComputeKey) is not { } calc || KpiComputeRegistry.Find(d.ComputeKey) is not { } f || KpiComputeRegistry.IsLiveOnly(d.ComputeKey)) continue;
            var versions = await store.VersionsAsync(d.Id, ct);
            var periods = new HashSet<(string Kind, DateOnly Start)>();
            foreach (var site in sites)
            {
                var today = SiteDateMath.Today(clock, site.TimeZone);
                var yesterday = today.AddDays(-1);
                var lastDay = await db.Set<KpiSnapshot>().Where(s => s.KpiDefinitionId == d.Id && s.ScopeKind == Run6ReportingValues.ScopeSite && s.SiteId == site.Id
                                                                     && s.PeriodKind == Run6ReportingValues.PeriodDay).MaxAsync(s => (DateOnly?)s.PeriodStart, ct);
                var from = lastDay is { } l ? l.AddDays(1) : yesterday;
                var floor = yesterday.AddDays(1 - catchup);
                if (from < floor) from = floor;
                var due = new List<(string, DateOnly)>();
                for (var day = from; day <= yesterday; day = day.AddDays(1)) due.Add((Run6ReportingValues.PeriodDay, day));
                due.Add((Run6ReportingValues.PeriodWeek, KpiPeriods.LastClosed(Run6ReportingValues.PeriodWeek, today)));
                due.Add((Run6ReportingValues.PeriodMonth, KpiPeriods.LastClosed(Run6ReportingValues.PeriodMonth, today)));
                foreach (var (kind, start) in due)
                {
                    periods.Add((kind, start));
                    var (done, _) = await EnsureSiteAsync(orgId, d, f, calc, versions, site, kind, start, repair: false, ct);
                    if (done) written++;
                }

                for (var day = yesterday.AddDays(1 - repairDays); day <= yesterday; day = day.AddDays(1))
                {
                    if (day >= from) continue; // written in this run
                    periods.Add((Run6ReportingValues.PeriodDay, day));
                    var (_, fixedRow) = await EnsureSiteAsync(orgId, d, f, calc, versions, site, Run6ReportingValues.PeriodDay, day, repair: true, ct);
                    if (fixedRow) repaired++;
                }
            }

            foreach (var (kind, start) in periods.OrderBy(p => p.Kind, StringComparer.Ordinal).ThenBy(p => p.Start))
            {
                var (done, fixedRow) = await EnsureRollUpAsync(orgId, d, versions, sites, kind, start, ct);
                if (done) written++;
                if (fixedRow) repaired++;
            }
        }

        if (written > 0 || repaired > 0) log.LogInformation("KPI snapshot run for organization {OrgId}: {Written} row(s) written, {Repaired} repaired", orgId, written, repaired);
        return new KpiSnapshotRunResult(true, written, repaired);
    }

    private async Task<(bool Written, bool Repaired)> EnsureSiteAsync(Guid orgId, KpiDefinition d, KpiFormula f, IKpiCalculator calc, List<KpiDefinitionVersion> versions,
        KpiSite site, string kind, DateOnly start, bool repair, CancellationToken ct)
    {
        var end = KpiPeriods.EndOf(kind, start);
        if (end >= SiteDateMath.Today(clock, site.TimeZone)) return (false, false); // only closed periods
        var current = await Current().AsNoTracking().FirstOrDefaultAsync(s => s.KpiDefinitionId == d.Id && s.ScopeKind == Run6ReportingValues.ScopeSite && s.SiteId == site.Id
                                                                               && s.PeriodKind == kind && s.PeriodStart == start, ct);
        if (current is not null && !repair) return (false, false);
        if (current is null && repair) return (false, false); // the repair pass only revisits stored rows
        var version = KpiStore.InForce(versions, end);
        if (version is null) return (false, false);
        var result = await calc.ComputeAsync(site, new KpiMoment(end, KpiPeriods.EndInstant(end, site.TimeZone), start), store.StoredParameters(f, version), ct);
        if (current is not null && Same(current, result)) return (false, false);
        // a repaired row keeps the version the period was first computed under (a new version never restates history, O7)
        var versionRow = current is null ? version : versions.First(v => v.Id == current.KpiDefinitionVersionId);
        if (current is not null && versionRow.Id != version.Id) return (false, false);
        var inserted = await InsertAsync(NewRow(orgId, d, versionRow, Run6ReportingValues.ScopeSite, site.Id, kind, start, end, result, current is null ? null : LateEntry, current?.Id,
            SystemActor.Id), ct);
        return (inserted && current is null, inserted && current is not null);
    }

    private async Task<(bool Written, bool Repaired)> EnsureRollUpAsync(Guid orgId, KpiDefinition d, List<KpiDefinitionVersion> versions, List<KpiSite> sites, string kind,
        DateOnly start, CancellationToken ct, string? because = null, Guid? actor = null, List<(KpiSnapshot Row, KpiSnapshot? Current, int VersionNo)>? written = null)
    {
        var end = KpiPeriods.EndOf(kind, start);
        var siteRows = await Current().AsNoTracking().Where(s => s.KpiDefinitionId == d.Id && s.ScopeKind == Run6ReportingValues.ScopeSite && s.PeriodKind == kind && s.PeriodStart == start)
            .ToListAsync(ct);
        if (sites.Any(s => siteRows.All(r => r.SiteId != s.Id))) return (false, false); // the roll-up waits until every site has closed the period
        var fig = Combine(siteRows, d.Unit)!;
        var result = new KpiResult(fig.Numerator, fig.Denominator, fig.Value, fig.ReasonCode, Counts(fig.Excluded), siteRows.Sum(r => r.NotAvailableCount),
            FailureCount: siteRows.Any(r => r.FailureCount is not null) ? siteRows.Sum(r => r.FailureCount ?? 0) : null, Detail: PmVersionsDetail(fig));
        var current = await Current().AsNoTracking().FirstOrDefaultAsync(s => s.KpiDefinitionId == d.Id && s.ScopeKind == Run6ReportingValues.ScopeAll && s.PeriodKind == kind
                                                                               && s.PeriodStart == start, ct);
        if (current is not null && Same(current, result)) return (false, false);
        var version = current is null ? KpiStore.InForce(versions, end) : versions.First(v => v.Id == current.KpiDefinitionVersionId);
        if (version is null) return (false, false);
        var row = NewRow(orgId, d, version, Run6ReportingValues.ScopeAll, null, kind, start, end, result, because ?? (current is null ? null : LateEntry),
            current?.Id, actor ?? SystemActor.Id);
        var inserted = await InsertAsync(row, ct);
        if (inserted) written?.Add((row, current, version.VersionNo));
        return (inserted && current is null, inserted && current is not null);
    }

    // ------------------------------------------------------------------------------------------------ helpers

    private IQueryable<KpiSnapshot> Current() => db.Set<KpiSnapshot>().Where(s => !db.Set<KpiSnapshot>().Any(n => n.SupersedesId == s.Id));

    private static CodedException NotComputed() =>
        new(422, ReportingErrors.KpiNotComputed, "Definition only, not yet computed: this KPI has no calculator in this release.");

    private KpiSnapshot NewRow(Guid orgId, KpiDefinition d, KpiDefinitionVersion v, string scopeKind, Guid? siteId, string kind, DateOnly start, DateOnly end, KpiResult r,
        string? reason, Guid? supersedes, Guid actor) =>
        new()
        {
            OrgId = orgId, Id = Ids.New(), KpiDefinitionId = d.Id, KpiDefinitionVersionId = v.Id, ScopeKind = scopeKind, SiteId = siteId, PeriodKind = kind, PeriodStart = start,
            PeriodEnd = end, Numerator = r.Numerator, Denominator = r.Denominator, Value = r.Value, ReasonCode = r.Value is null ? r.ReasonCode ?? Run6ReportingValues.ReasonNoData : null,
            Excluded = r.ExcludedJson().ToJsonString(), ExcludedCount = r.ExcludedCount, NotAvailableCount = r.NotAvailable, ComputedAt = clock.UtcNow, ComputeReason = reason,
            SupersedesId = supersedes, CreatedBy = actor, FailureCount = r.FailureCount, Breakdown = r.BreakdownJson()?.ToJsonString(),
        };

    /// <summary>Inserts a job row; a row another worker already wrote for the key (unique index) writes nothing (ON CONFLICT DO NOTHING keeps the transaction usable).</summary>
    private async Task<bool> InsertAsync(KpiSnapshot r, CancellationToken ct) =>
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO app.kpi_snapshot (org_id, id, kpi_definition_id, kpi_definition_version_id, scope_kind, site_id, period_kind, period_start, period_end, numerator,
                denominator, value, reason_code, excluded, excluded_count, not_available_count, computed_at, compute_reason, supersedes_id, created_by, failure_count, breakdown)
            VALUES ({r.OrgId}, {r.Id}, {r.KpiDefinitionId}, {r.KpiDefinitionVersionId}, {r.ScopeKind}, {r.SiteId}, {r.PeriodKind}, {r.PeriodStart}, {r.PeriodEnd}, {r.Numerator},
                {r.Denominator}, {r.Value}, {r.ReasonCode}, {r.Excluded}::jsonb, {r.ExcludedCount}, {r.NotAvailableCount}, {r.ComputedAt}, {r.ComputeReason}, {r.SupersedesId},
                {r.CreatedBy}, {r.FailureCount}, {r.Breakdown}::jsonb)
            ON CONFLICT DO NOTHING
            """, ct) > 0;

    private static bool Same(KpiSnapshot s, KpiResult r)
    {
        var reason = r.Value is null ? r.ReasonCode ?? Run6ReportingValues.ReasonNoData : null;
        static decimal? R(decimal? d) => d is { } x ? decimal.Round(x, KpiUnits.Scale) : null; // numeric(18,4) as stored
        if (s.Value != R(r.Value) || s.Numerator != R(r.Numerator) || s.Denominator != R(r.Denominator) || s.ReasonCode != reason) return false;
        var stored = Counts(JsonNode.Parse(s.Excluded) as JsonObject);
        return stored.Count == r.Excluded.Count && stored.All(kv => r.Excluded.TryGetValue(kv.Key, out var n) && n == kv.Value);
    }

    private static Dictionary<string, int> Counts(JsonObject? o)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (o is null) return map;
        foreach (var (k, v) in o)
        {
            if (v is JsonValue jv && jv.TryGetValue<int>(out var n)) map[k] = n;
        }

        return map;
    }

    private sealed record Figure(decimal? Numerator, decimal? Denominator, decimal? Value, string? ReasonCode, JsonObject Excluded, DateTimeOffset ComputedAt,
        IReadOnlyList<int>? PmVersions = null, IReadOnlyDictionary<int, int>? PmCounted = null, IReadOnlyDictionary<int, int>? PmExcluded = null);

    /// <summary>Run 7 CO-R7-17 (L-A2): the per-version counts summed over the rows, or nulls when any row predates the counts key.</summary>
    private static (IReadOnlyDictionary<int, int>? Counted, IReadOnlyDictionary<int, int>? Excluded) PmCountsOf(IEnumerable<KpiSnapshot> rows)
    {
        var counted = new Dictionary<int, int>();
        var excluded = new Dictionary<int, int>();
        var any = false;
        foreach (var r in rows)
        {
            var b = r.Breakdown is null ? null : JsonNode.Parse(r.Breakdown) as JsonObject;
            if (KpiComputeRegistry.PmVersionsOf(b).Count == 0) continue; // a row with no PM versions adds nothing
            if (KpiComputeRegistry.PmCountsOf(b) is not { } c) return (null, null);
            any = true;
            foreach (var (v, n) in c.Counted) counted[v] = counted.GetValueOrDefault(v) + n;
            foreach (var (v, n) in c.Excluded) excluded[v] = excluded.GetValueOrDefault(v) + n;
        }

        return any ? (counted, excluded) : (null, null);
    }

    private static Figure WithCounts(Figure f, IEnumerable<KpiSnapshot> rows)
    {
        var (counted, excluded) = PmCountsOf(rows);
        return f with { PmCounted = counted, PmExcluded = excluded };
    }

    private static List<int> PmVersionsOf(IEnumerable<KpiSnapshot> rows) =>
        [.. rows.SelectMany(r => KpiComputeRegistry.PmVersionsOf(r.Breakdown is null ? null : JsonNode.Parse(r.Breakdown) as JsonObject)).Distinct().Order()];

    /// <summary>The stored breakdown of a roll-up of pm.compliance site rows: the union of the PM KPI definition versions they applied (CSE-R6-02).</summary>
    private static JsonObject? PmVersionsDetail(Figure fig) =>
        fig.PmVersions is not { Count: > 0 } versions ? null
        : fig.PmCounted is null && fig.PmExcluded is null ? new JsonObject { [KpiResult.PmVersionsKey] = new JsonArray([.. versions.Select(v => (JsonNode?)v)]) }
        : KpiResult.PmBreakdown(versions, fig.PmCounted, fig.PmExcluded);

    /// <summary>Adds snapshot rows of one period (numerators and denominators are additive, BR-RPT-30); null when there is no row.</summary>
    private static Figure? Combine(IReadOnlyList<KpiSnapshot> rows, string unit)
    {
        if (rows.Count == 0) return null;
        if (rows.Count == 1)
        {
            var r = rows[0];
            return WithCounts(new Figure(r.Numerator, r.Denominator, r.Value, r.ReasonCode, JsonNode.Parse(r.Excluded) as JsonObject ?? [], r.ComputedAt, PmVersionsOf(rows)), rows);
        }

        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            foreach (var (k, n) in Counts(JsonNode.Parse(r.Excluded) as JsonObject)) excluded[k] = excluded.GetValueOrDefault(k) + n;
        }

        var sum = Sum([.. rows.Select(r => new KpiResult(r.Numerator, r.Denominator, r.Value, r.ReasonCode, new Dictionary<string, int>(), r.NotAvailableCount))], unit);
        var json = new JsonObject();
        foreach (var (k, n) in excluded.OrderBy(kv => kv.Key, StringComparer.Ordinal)) json[k] = n;
        return WithCounts(new Figure(sum.Numerator, sum.Denominator, sum.Value, sum.ReasonCode, json, rows.Max(r => r.ComputedAt), PmVersionsOf(rows)), rows);
    }

    /// <summary>The sum of site figures: a ratio is recomputed from the summed parts; a count or amount is the sum; no figure stays no figure.</summary>
    internal static KpiResult Sum(IReadOnlyList<KpiResult> parts, string unit)
    {
        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in parts)
        {
            foreach (var (k, n) in p.Excluded) excluded[k] = excluded.GetValueOrDefault(k) + n;
        }

        var notAvailable = parts.Sum(p => p.NotAvailable);
        if (parts.Count == 1) return parts[0] with { Excluded = excluded };
        int? failures = parts.Any(p => p.FailureCount is not null) ? parts.Sum(p => p.FailureCount ?? 0) : null;
        // a common scale (turns annualised: the same period length at every site) is applied again to the summed parts
        var scales = parts.Where(p => p.Value is not null).Select(p => p.Scale).Distinct().ToList();
        var scale = scales.Count == 1 ? scales[0] ?? decimal.One : decimal.One;
        var withValue = parts.Where(p => p.Value is not null || p.Numerator is not null).ToList();
        if (withValue.Count == 0)
            return new KpiResult(null, null, null, parts.Select(p => p.ReasonCode).FirstOrDefault(r => r is not null) ?? Run6ReportingValues.ReasonNoData, excluded, notAvailable,
                FailureCount: failures);
        decimal? num = withValue.Any(p => p.Numerator is not null) ? withValue.Sum(p => p.Numerator ?? decimal.Zero) : null;
        decimal? den = withValue.Any(p => p.Denominator is not null) ? withValue.Sum(p => p.Denominator ?? decimal.Zero) : null;
        decimal? value;
        if (den is { } dv)
        {
            value = dv == decimal.Zero ? null : (num ?? decimal.Zero) / dv * (unit == Run6ReportingValues.UnitPercent ? KpiUnits.PercentScale : decimal.One) * scale;
        }
        else
        {
            value = withValue.Sum(p => p.Value ?? p.Numerator ?? decimal.Zero);
        }

        if (value is { } v) value = decimal.Round(v, KpiUnits.Scale);
        return new KpiResult(num, den, value, value is null ? Run6ReportingValues.ReasonNoData : null, excluded, notAvailable, FailureCount: failures,
            Scale: scale == decimal.One ? null : scale, PmVersions: MergeVersions(parts, p => p.PmVersions), PmExcluded: MergeVersions(parts, p => p.PmExcluded));
    }

    private static SortedDictionary<int, int>? MergeVersions(IReadOnlyList<KpiResult> parts, Func<KpiResult, IReadOnlyDictionary<int, int>?> of)
    {
        if (parts.All(p => of(p) is null)) return null;
        var merged = new SortedDictionary<int, int>();
        foreach (var (v, n) in parts.Select(of).Where(m => m is not null).SelectMany(m => m!)) merged[v] = merged.GetValueOrDefault(v) + n;
        return merged;
    }

    /// <summary>
    /// CSE-R6-07: the bad-actors lists of several sites merged and re-ranked by the version's rank_by (the calculator's order: downtime hours,
    /// failures or the ranking cost, ties as the calculator), the top top_n kept and renumbered; the value is the number of assets listed.
    /// </summary>
    internal static KpiResult MergeRanked(IReadOnlyList<KpiResult> parts, KpiParameters parameters)
    {
        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (k, n) in parts.SelectMany(p => p.Excluded)) excluded[k] = excluded.GetValueOrDefault(k) + n;
        var cost = new Dictionary<Guid, decimal>();
        foreach (var (k, c) in parts.Where(p => p.RankCost is not null).SelectMany(p => p.RankCost!)) cost[k] = c;
        var hours = new Dictionary<Guid, decimal>();
        foreach (var (k, h) in parts.Where(p => p.RankHours is not null).SelectMany(p => p.RankHours!)) hours[k] = h;
        var items = parts.Where(p => p.Items is not null).SelectMany(p => p.Items!).OfType<JsonObject>().Select(o => (JsonObject)o.DeepClone()).ToList();
        // CR_07: rank on the unrounded hours the calculator ranked on (the listed downtimeHours is rounded)
        decimal Hours(JsonObject o) => o["assetId"] is JsonValue id && id.TryGetValue<Guid>(out var a) && hours.TryGetValue(a, out var raw) ? raw
            : o["downtimeHours"] is JsonValue v && v.TryGetValue<decimal>(out var h) ? h : decimal.Zero;
        static int Failures(JsonObject o) => o["failures"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
        static string Tag(JsonObject o) => o["tag"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : string.Empty;
        decimal Cost(JsonObject o) => o["assetId"] is JsonValue v && v.TryGetValue<Guid>(out var id) ? cost.GetValueOrDefault(id) : decimal.Zero;
        var ranked = parameters.Text("rank_by") switch
        {
            "failures" => items.OrderByDescending(Failures).ThenByDescending(Hours).ThenBy(Tag, StringComparer.Ordinal),
            "cost" => items.OrderByDescending(Cost).ThenByDescending(Hours).ThenBy(Tag, StringComparer.Ordinal),
            _ => items.OrderByDescending(Hours).ThenByDescending(Failures).ThenBy(Tag, StringComparer.Ordinal),
        };
        var top = ranked.Take(parameters.Int("top_n")).ToList();
        var list = new JsonArray();
        var rank = 0;
        foreach (var o in top)
        {
            o["rank"] = ++rank;
            list.Add(o);
        }

        return new KpiResult(top.Count, null, top.Count, null, excluded, parts.Sum(p => p.NotAvailable), Items: list);
    }

    /// <summary>CSE-R6-06: whether the KPI needs the cost right under the version in force on <paramref name="date"/> (bad actors ranked by cost).</summary>
    private bool NeedsCost(KpiDefinition d, KpiFormula f, IReadOnlyList<KpiDefinitionVersion> versions, DateOnly date)
    {
        var v = KpiStore.InForce(versions, date);
        return KpiCostRule.NeedsCost(d, v is null ? null : store.StoredParameters(f, v));
    }

    /// <summary>Contract 0: the stricter per-site cost rule; a single-site read uses the cost right AT that site.</summary>
    private async Task<bool> CostAllowedAsync(DatasetScope scope, Guid? siteId, CancellationToken ct) =>
        scope.CostAllowed || (siteId is { } one && await gate.CostAllowedAtAsync(one, ct));
}
