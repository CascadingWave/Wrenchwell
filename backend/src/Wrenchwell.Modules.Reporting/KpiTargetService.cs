using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// KPI targets (RPT-14, R 5.1, contract section 6; C-07, C-14, F-20): customer-set, effective-dated, never back-dated, never edited (a change
/// is a new row plus effective_to on the previous open target of the same scope, one unit of work). Setting needs reports.edit AND the KPI's
/// source verb at the site (an organization-wide target: at every site); a cost KPI also needs the cost right. Asset-class targets are not
/// built (422 scope_not_supported). A KPI with direction none takes no target (422 kpi_no_direction). No second approver; audited.
/// </summary>
public sealed class KpiTargetService(AppDbContext db, ReportAccess gate, KpiStore store, KpiRag rag, IAuditWriter audit, IClock clock)
{
    private const int NoteMax = 300;

    public async Task<IReadOnlyList<KpiTargetView>> ListAsync(string? kpi, Guid? siteId, bool history, CancellationToken ct)
    {
        await gate.EnsureCatalogAsync(ct);
        var sites = await store.SitesAsync(ct);
        if (siteId is { } sid && !sites.ContainsKey(sid)) throw new NotFoundException("Site");
        List<(KpiDefinition Def, DatasetScope Scope)> kpis = [];
        if (!string.IsNullOrWhiteSpace(kpi))
        {
            var (d, f) = await store.DefinitionAsync(kpi.Trim(), ct);
            var scope = await gate.ScopeAsync(f.Sources, null, ct);
            if (siteId is { } s && !scope.Covers(s)) throw new NotFoundException("Site");
            kpis.Add((d, scope));
        }
        else
        {
            foreach (var d in await store.DefinitionsAsync(ct))
            {
                if (KpiComputeRegistry.Find(d.ComputeKey) is not { } f) continue;
                try
                {
                    kpis.Add((d, await gate.ScopeAsync(f.Sources, null, ct)));
                }
                catch (CodedException)
                {
                    // no source verb at any site: the KPI's targets are not listed
                }
            }

            if (siteId is { } s && kpis.All(k => !k.Scope.Covers(s))) throw new NotFoundException("Site");
        }

        var today = await store.OrgTodayAsync(ct);
        var ids = kpis.Select(k => k.Def.Id).ToList();
        var q = db.Set<KpiTarget>().AsNoTracking().Where(t => ids.Contains(t.KpiDefinitionId));
        if (siteId is { } only) q = q.Where(t => t.SiteId == only);
        // K297: a target replaced on or before its own start (empty window, effective_to < effective_from) never applies: not current
        if (!history) q = q.Where(t => (t.EffectiveTo == null || t.EffectiveTo >= today) && (t.EffectiveTo == null || t.EffectiveTo >= t.EffectiveFrom));
        var rows = await q.OrderBy(t => t.KpiDefinitionId).ThenBy(t => t.SiteId).ThenByDescending(t => t.EffectiveFrom).ToListAsync(ct);
        var names = await store.NamesAsync(rows.Select(r => (Guid?)r.SetBy), ct);
        var byId = kpis.ToDictionary(k => k.Def.Id);
        return
        [
            .. rows.Where(r =>
                {
                    var (d, scope) = byId[r.KpiDefinitionId];
                    if (d.NeedsCost && !scope.CostAllowed) return false; // a cost KPI's targets need the cost right
                    return r.SiteId is not { } site || scope.Covers(site);
                })
                .Select(r => View(byId[r.KpiDefinitionId].Def, r, sites, names, null)),
        ];
    }

    /// <remarks>Run 6 R3a (PLT-31): <paramref name="source"/> names the import batch and row of a kpi_targets import (null from the form); it rides in the audit payload.</remarks>
    public async Task<KpiTargetView> SetAsync(KpiTargetBody body, CancellationToken ct, object? source = null)
    {
        var (d, f) = await store.DefinitionAsync(body.KpiCode?.Trim() ?? string.Empty, ct);
        var sites = await store.SitesAsync(ct);
        if (body.SiteId is { } sid && !sites.ContainsKey(sid)) throw new NotFoundException("Site");
        var scope = await gate.ScopeAsync(f.Sources, null, ct);
        if (body.SiteId is { } site && !scope.Covers(site)) throw new NotFoundException("Site");
        if (body.SiteId is null && !scope.AllSitesVisible)
            throw new CodedException(403, ReportingErrors.ReportSourceForbidden, "An organization-wide target needs the KPI's source permission at every site.");
        if (d.NeedsCost && !scope.CostAllowed) throw new ForbiddenException("A target on a cost KPI needs work_orders.view_costs at every site in scope.");
        if (body.AssetClassId is not null)
            throw new CodedException(422, ReportingErrors.ScopeNotSupported, "Targets by asset class are not available yet; set a site or organization-wide target.",
                KpiLibraryService.Errors("assetClassId", "Targets by asset class are not available yet."));
        var direction = d.Direction switch
        {
            Run6ReportingValues.DirectionUp => Run6ReportingValues.TargetHigherIsBetter,
            Run6ReportingValues.DirectionDown => Run6ReportingValues.TargetLowerIsBetter,
            _ => throw new CodedException(422, ReportingErrors.KpiNoDirection, "This KPI has no better direction, so it takes no target."),
        };
        if (body.Value is not { } value || value < decimal.Zero)
            throw new CodedException(422, ReportingErrors.TargetValueInvalid, "Enter a target of zero or more.", KpiLibraryService.Errors("value", "Enter a number of zero or more."));
        var today = body.SiteId is { } s2 ? SiteDateMath.Today(clock, sites[s2].TimeZone) : await store.OrgTodayAsync(ct);
        if (body.EffectiveFrom is not { } from || from < today)
            throw new CodedException(422, ReportingErrors.TargetEffectiveDatePast, "A target takes effect today or later, never on a past date.",
                KpiLibraryService.Errors("effectiveFrom", "Choose today or a later date."));
        var note = KpiLibraryService.Clean(body.Note);
        if (note is { Length: > NoteMax }) throw new ValidationException("note", $"Keep the note to {NoteMax} characters.");

        var previous = await db.Set<KpiTarget>().FirstOrDefaultAsync(t => t.KpiDefinitionId == d.Id && t.SiteId == body.SiteId && t.EffectiveTo == null, ct);
        if (previous is not null)
        {
            var to = from.AddDays(-1);
            var floor = previous.EffectiveFrom.AddDays(-1);
            previous.EffectiveTo = to < floor ? floor : to;
            previous.UpdatedBy = gate.ActorId;
            await db.SaveChangesAsync(ct); // the open-target index first, then the new row (same unit of work)
        }

        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var row = new KpiTarget
        {
            OrgId = orgId, Id = Ids.New(), KpiDefinitionId = d.Id, SiteId = body.SiteId, Value = value, Direction = direction, EffectiveFrom = from, Note = note,
            SetBy = gate.ActorId, SetAt = clock.UtcNow, CreatedBy = gate.ActorId, UpdatedBy = gate.ActorId,
        };
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            throw new ConflictException("Someone set a target for this KPI and scope at the same moment. Reload and try again.");
        }

        await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiTargetSet, ReportingEntityTypes.KpiTarget, row.Id,
            previous is null ? null : new { kpi = d.Code, site_id = previous.SiteId, value = previous.Value, effective_from = previous.EffectiveFrom, effective_to = previous.EffectiveTo },
            new { kpi = d.Code, site_id = row.SiteId, asset_class_id = (Guid?)null, value = row.Value, direction, effective_from = row.EffectiveFrom, note, source }, note, row.SiteId), ct);
        var names = await store.NamesAsync([row.SetBy], ct);
        return View(d, row, sites, names, null);
    }

    /// <summary>The targets of one KPI and scope (site rows and organization-wide rows), for the trend.</summary>
    public Task<List<KpiTarget>> ForTrendAsync(Guid definitionId, Guid? siteId, bool includeOrgWide, CancellationToken ct) =>
        db.Set<KpiTarget>().AsNoTracking().Where(t => t.KpiDefinitionId == definitionId && ((siteId != null && t.SiteId == siteId) || (includeOrgWide && t.SiteId == null)))
            .OrderBy(t => t.EffectiveFrom).ToListAsync(ct);

    /// <summary>Target in force on a date: the site row, else the organization-wide row, else none (R 5.1).</summary>
    public static KpiTarget? InForce(IReadOnlyList<KpiTarget> targets, Guid? siteId, DateOnly date)
    {
        bool On(KpiTarget t) => t.EffectiveFrom <= date && (t.EffectiveTo is null || t.EffectiveTo >= date);
        return targets.Where(t => siteId is not null && t.SiteId == siteId && On(t)).OrderByDescending(t => t.EffectiveFrom).FirstOrDefault()
               ?? targets.Where(t => t.SiteId == null && On(t)).OrderByDescending(t => t.EffectiveFrom).FirstOrDefault();
    }

    public Task<decimal> BandAsync(CancellationToken ct) => rag.BandAsync(ct);

    private static KpiTargetView View(KpiDefinition d, KpiTarget t, IReadOnlyDictionary<Guid, KpiSite> sites, IReadOnlyDictionary<Guid, string> names, string? status) =>
        new(t.Id, d.Code, d.Name, t.SiteId, t.SiteId is { } s && sites.TryGetValue(s, out var site) ? site.Name : null, t.Value, t.Direction, t.EffectiveFrom, t.EffectiveTo, t.Note,
            t.SetBy, names.GetValueOrDefault(t.SetBy), t.SetAt, t.RowVersion, status, KpiRag.Text(status));
}
