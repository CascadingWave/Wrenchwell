using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Access.Contracts;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>
/// Saved reports and their shares (RPT-02, RPT-01; spec 8.1 to 8.4; Addendum D11, D22; contract 3). A saved report stores a validated
/// builder spec (a definition, never data, never SQL), re-validated against the allow-list on every write and every run. SR1 save
/// (reports.create; the caller holds the dataset's source verb at a site; name 1 to 80 unique per owner among active reports, 409
/// report_name_taken), SR2 edit (the owner or reports.administer; row version), SR3 share or unshare to roles and sites (the owner or
/// reports.administer; roles and sites must exist, 422 share_target_invalid), SR4 retire (the owner or reports.administer; a reason; final).
/// Sharing NEVER widens data: every run and export uses the VIEWER's own access (cost columns absent, own sites only, a foreign site 404).
/// Retained, retire only (no DELETE; DeleteGuard refuses record-specifically). Another organization's id is 404 like a missing one.
/// Events reporting.report.saved (created, edited), reporting.report.shared (shared, unshared, targets) and reporting.report.retired.
/// </summary>
public sealed class SavedReportService(AppDbContext db, ReportBuilder builder, ReportAccess gate, KpiStore store, IAuditWriter audit, IClock clock, RuleLookup rules)
{
    private const int NameMax = 80;
    private const int DescriptionMax = 500;
    private const int SpecMaxBytes = 20480;
    private const int ReasonMin = 3;
    private const int ReasonMax = 500;
    public const string ShareRules = "reporting.share";
    public const string MaxSharesKey = "max_shares_per_object";
    private const string Entity = "Saved report";

    // ------------------------------------------------------------------------------------------------ reads

    /// <summary>GET /reports/saved: the caller's own active reports and the active reports shared with one of the caller's roles.</summary>
    public async Task<IReadOnlyList<SavedReportView>> ListAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        var roles = await RolesAsync(ct);
        var sharedIds = await db.Set<ReportShare>().AsNoTracking()
            .Where(s => s.SavedReportId != null && s.RemovedAt == null && s.ShareKind == Run6ReportingValues.ShareRole && roles.Contains(s.RoleId!.Value))
            .Select(s => s.SavedReportId!.Value).Distinct().ToListAsync(ct);
        var rows = await db.Set<SavedReport>().AsNoTracking()
            .Where(r => r.State == Run6ReportingValues.StateActive && (r.OwnerUserId == me || (r.Visibility == Run6ReportingValues.VisibilityShared && sharedIds.Contains(r.Id))))
            .OrderBy(r => r.Name).ThenBy(r => r.Id).ToListAsync(ct);
        var visible = new List<SavedReport>();
        foreach (var r in rows)
        {
            if (r.OwnerUserId == me || await SiteNarrowingAllowsAsync(r.Id, ct)) visible.Add(r);
        }

        return await ViewsAsync(visible, roles, ct);
    }

    public async Task<SavedReportView> GetAsync(Guid id, CancellationToken ct)
    {
        var (row, roles) = await VisibleAsync(id, track: false, ct);
        return (await ViewsAsync([row], roles, ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ SR1 save, SR2 edit

    public async Task<SavedReportView> CreateAsync(SavedReportBody body, CancellationToken ct)
    {
        var (name, description, spec) = await ValidateAsync(body, ct);
        var now = clock.UtcNow;
        var row = new SavedReport
        {
            OrgId = db.ScopeOrgId ?? throw new TenantContextRequiredException(), Id = Ids.New(), OwnerUserId = gate.ActorId, Name = name, Description = description,
            DatasetCode = spec.Dataset, BaseReportCode = Code(body.BaseReportCode), Spec = ReportBuilder.ToJson(spec).ToJsonString(), SpecVersion = 1,
            Visibility = Run6ReportingValues.VisibilityPrivate, State = Run6ReportingValues.StateActive, CreatedAt = now, CreatedBy = gate.ActorId, UpdatedAt = now,
            UpdatedBy = gate.ActorId,
        };
        db.Add(row);
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ReportSaved, ReportingEntityTypes.SavedReport, row.Id, null,
            new { kind = "created", name, dataset = spec.Dataset, columns = spec.Columns, base_report_code = row.BaseReportCode }), ct);
        return (await ViewsAsync([row], await RolesAsync(ct), ct))[0];
    }

    public async Task<SavedReportView> UpdateAsync(Guid id, SavedReportBody body, CancellationToken ct)
    {
        var (row, roles) = await VisibleAsync(id, track: true, ct);
        await EnsureOwnerAsync(row, ct);
        if (row.State != Run6ReportingValues.StateActive) throw new ConflictException("This report was retired; a retired report is not edited. Copy it as a new report.");
        if (body.RowVersion is { } rv && rv != row.RowVersion) throw new ConcurrencyException(new { row.Id, row.RowVersion });
        var (name, description, spec) = await ValidateAsync(body, ct);
        var specText = ReportBuilder.ToJson(spec).ToJsonString();
        var changed = new List<string>();
        if (row.Name != name) changed.Add("name");
        if (row.Description != description) changed.Add("description");
        if (row.DatasetCode != spec.Dataset) changed.Add("dataset");
        if (!JsonNode.DeepEquals(JsonNode.Parse(row.Spec), JsonNode.Parse(specText))) changed.Add("spec");
        var old = new { name = row.Name, dataset = row.DatasetCode };
        row.Name = name;
        row.Description = description;
        row.DatasetCode = spec.Dataset;
        row.Spec = specText;
        row.UpdatedAt = clock.UtcNow;
        row.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ReportSaved, ReportingEntityTypes.SavedReport, row.Id, old,
            new { kind = "edited", name, dataset = spec.Dataset, changed_fields = changed }), ct);
        return (await ViewsAsync([row], roles, ct))[0];
    }

    private async Task<(string Name, string? Description, ReportSpec Spec)> ValidateAsync(SavedReportBody body, CancellationToken ct)
    {
        var name = body.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > NameMax) throw new ValidationException("name", $"Give the report a name of 1 to {NameMax} characters.");
        var description = string.IsNullOrWhiteSpace(body.Description) ? null : body.Description.Trim();
        if (description is { Length: > DescriptionMax }) throw new ValidationException("description", $"Keep the description to {DescriptionMax} characters.");
        var specBody = body.Spec?.DeepClone() as JsonObject ?? throw new ValidationException("spec", "Send the report spec.");
        if (specBody["dataset"] is null && body.Dataset is not null) specBody["dataset"] = body.Dataset;
        var spec = ReportBuilder.Parse(specBody);
        if (body.Dataset is { } ds && ds != spec.Dataset) throw new ValidationException("dataset", "The dataset does not match the spec's dataset.");
        // the saver's own access: an unknown column, a bad operator or value 422, a cost column without the right 422, a foreign site 404
        await builder.CompileAsync(spec, SpecMode.Builder, null, null, null, ct);
        // Gate 4 (QA qa19 finding, the item 34 class): measured as the database stores it (jsonb text adds spaces), the same measure as
        // ck_saved_report_spec_size, so a spec between the two measures answers 422 and never the generic 409 of the check violation
        var specJson = ReportBuilder.ToJson(spec).ToJsonString();
        if (Encoding.UTF8.GetByteCount(specJson) > SpecMaxBytes
            || await db.Database.SqlQuery<int>($"SELECT octet_length(({specJson})::jsonb::text) AS \"Value\"").SingleAsync(ct) > SpecMaxBytes)
            throw new CodedException(422, ReportingErrors.SpecInvalid, "The report spec is larger than 20 KB; remove filters or values.");
        return (name, description, spec);
    }

    private static string? Code(string? code) => string.IsNullOrWhiteSpace(code) ? null : code.Trim();

    // ------------------------------------------------------------------------------------------------ SR3 share, SR4 retire

    /// <summary>SR3: the body is the full audience (role lines, site lines narrowing it); lines not in it are removed (unshare), new ones added.</summary>
    public async Task<SavedReportView> ShareAsync(Guid id, SavedReportShareBody body, CancellationToken ct)
    {
        var (row, roles) = await VisibleAsync(id, track: true, ct);
        await EnsureOwnerAsync(row, ct);
        if (row.State != Run6ReportingValues.StateActive) throw new ConflictException("This report was retired; a retired report is not shared.");
        var roleIds = (body.Roles ?? []).Distinct().ToList();
        var siteIds = (body.SiteIds ?? []).Distinct().ToList();
        var maxShares = await rules.IntAsync(ShareRules, MaxSharesKey, ct); // K316: rule data
        if (roleIds.Count + siteIds.Count > maxShares) throw Target($"A report is shared with at most {maxShares} roles and sites.");
        var knownRoles = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (knownRoles.Count != roleIds.Count) throw Target("A role of the audience does not exist.");
        var sites = await store.SitesAsync(ct);
        if (siteIds.Any(s => !sites.ContainsKey(s))) throw Target("A site of the audience does not exist.");

        var now = clock.UtcNow;
        var live = await db.Set<ReportShare>().Where(s => s.SavedReportId == row.Id && s.RemovedAt == null).ToListAsync(ct);
        var removed = live.Where(s => s.ShareKind == Run6ReportingValues.ShareRole ? !roleIds.Contains(s.RoleId!.Value) : !siteIds.Contains(s.SiteId!.Value)).ToList();
        foreach (var s in removed)
        {
            s.RemovedAt = now;
            s.RemovedBy = gate.ActorId;
            s.UpdatedAt = now;
            s.UpdatedBy = gate.ActorId;
        }

        // removals first: the live unique index is not deferrable
        await db.SaveChangesAsync(ct);
        var added = new List<ReportShare>();
        foreach (var r in roleIds.Where(r => !live.Any(s => s.RoleId == r && s.RemovedAt == null)))
            added.Add(Line(row, Run6ReportingValues.ShareRole, r, null, now));
        foreach (var s in siteIds.Where(s => !live.Any(x => x.SiteId == s && x.RemovedAt == null)))
            added.Add(Line(row, Run6ReportingValues.ShareSite, null, s, now));
        db.AddRange(added);
        var shared = roleIds.Count + siteIds.Count > 0;
        row.Visibility = shared ? Run6ReportingValues.VisibilityShared : Run6ReportingValues.VisibilityPrivate;
        row.UpdatedAt = now;
        row.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ReportShared, ReportingEntityTypes.SavedReport, row.Id,
            new { roles = live.Where(s => s.RoleId != null).Select(s => s.RoleId), sites = live.Where(s => s.SiteId != null).Select(s => s.SiteId) },
            new
            {
                kind = shared ? "shared" : "unshared", name = row.Name, roles = roleIds, sites = siteIds, added = added.Count, removed = removed.Count,
                note = "Viewers see only what their own access allows",
            }), ct);
        return (await ViewsAsync([row], roles, ct))[0];
    }

    private ReportShare Line(SavedReport row, string kind, Guid? role, Guid? site, DateTimeOffset now) => new()
    {
        OrgId = row.OrgId, Id = Ids.New(), SavedReportId = row.Id, ShareKind = kind, RoleId = role, SiteId = site, SharedBy = gate.ActorId, SharedAt = now, CreatedAt = now,
        CreatedBy = gate.ActorId, UpdatedAt = now, UpdatedBy = gate.ActorId,
    };

    private static CodedException Target(string message) => new(422, ReportingErrors.ShareTargetInvalid, message);

    public async Task<SavedReportView> RetireAsync(Guid id, SavedReportRetireBody body, CancellationToken ct)
    {
        var (row, roles) = await VisibleAsync(id, track: true, ct);
        await EnsureOwnerAsync(row, ct);
        var reason = body.Reason?.Trim();
        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
            throw new CodedException(422, ReportingErrors.ReasonRequired, $"Give the reason for retiring the report ({ReasonMin} to {ReasonMax} characters).");
        if (body.RowVersion is { } rv && rv != row.RowVersion) throw new ConcurrencyException(new { row.Id, row.RowVersion });
        if (row.State != Run6ReportingValues.StateActive) throw new ConflictException("This report is already retired.");
        var now = clock.UtcNow;
        row.State = Run6ReportingValues.StateRetired;
        row.RetiredAt = now;
        row.RetiredBy = gate.ActorId;
        row.RetiredReason = reason;
        row.UpdatedAt = now;
        row.UpdatedBy = gate.ActorId;
        await SaveAsync(ct);
        await audit.WriteAsync(new AuditEntry(ReportingEvents.ReportRetired, ReportingEntityTypes.SavedReport, row.Id, new { state = Run6ReportingValues.StateActive },
            new { name = row.Name, state = row.State, schedules_paused = 0 }, reason), ct);
        return (await ViewsAsync([row], roles, ct))[0];
    }

    // ------------------------------------------------------------------------------------------------ run and export (the VIEWER's access)

    public async Task<ReportRunResult> RunAsync(Guid id, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, int page, int pageSize, CancellationToken ct,
        bool print = false)
    {
        var (row, spec) = await RunnableAsync(id, ct);
        var compiled = await builder.CompileAsync(spec, SpecMode.Saved, siteId, ReportCatalog.QueryFilters(query, null), null, ct);
        return await builder.RunAsync(compiled, row.Id.ToString(), row.Name, page, pageSize, true, ct, print);
    }

    public async Task<CsvStream> ExportAsync(Guid id, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct)
    {
        var e = await CompileExportAsync(id, siteId, query, ct);
        return await builder.ExportAsync(e.Compiled, e.Code, e.FileStem, ct);
    }

    /// <summary>
    /// Run 7 ONB-R7-8: the saved report compiled for an export with the caller's (or, in the queued job, the requester's) access: reports.export
    /// plus the source area's export verb at the sites in scope, cost and price columns absent without the right.
    /// </summary>
    public async Task<ReportExportSource> CompileExportAsync(Guid id, Guid? siteId, IEnumerable<KeyValuePair<string, string>> query, CancellationToken ct,
        string? specSnapshot = null)
    {
        // Review fix round 2 (33): a queued export compiles the spec it was queued with (the snapshot); the visibility and state checks
        // still read the saved report as it is now
        var (row, current) = await RunnableAsync(id, ct);
        var spec = specSnapshot is null ? current : ReportBuilder.Parse(JsonNode.Parse(specSnapshot) as JsonObject);
        var ds = ReportDatasets.Find(spec.Dataset) ?? throw new CodedException(422, ReportingErrors.DatasetUnknown, "The saved report's dataset is no longer in the catalog.");
        var compiled = await builder.CompileAsync(spec, SpecMode.Saved, siteId, ReportCatalog.QueryFilters(query, null), ReportBuilder.ExportSources(ds), ct);
        return new ReportExportSource("saved:" + row.Id, "saved-report-" + row.Id.ToString("N")[..12], row.Name, compiled, specSnapshot ?? row.Spec);
    }

    private async Task<(SavedReport Row, ReportSpec Spec)> RunnableAsync(Guid id, CancellationToken ct)
    {
        var (row, _) = await VisibleAsync(id, track: false, ct);
        if (row.State != Run6ReportingValues.StateActive) throw new ConflictException("This report was retired. Copy it as a new report to run it again.");
        return (row, ReportBuilder.Parse(JsonNode.Parse(row.Spec) as JsonObject));
    }

    // ------------------------------------------------------------------------------------------------ visibility

    /// <summary>The report when the caller owns it, holds reports.administer, or is in its live audience; otherwise 404 (one body, any organization).</summary>
    private async Task<(SavedReport Row, IReadOnlyList<Guid> Roles)> VisibleAsync(Guid id, bool track, CancellationToken ct)
    {
        var q = db.Set<SavedReport>().Where(r => r.Id == id);
        var row = await (track ? q : q.AsNoTracking()).FirstOrDefaultAsync(ct) ?? throw new NotFoundException(Entity);
        var roles = await RolesAsync(ct);
        if (row.OwnerUserId == gate.ActorId || await gate.HasAsync(Areas.Reports, Actions.Administer, ct)) return (row, roles);
        if (row.State == Run6ReportingValues.StateActive && row.Visibility == Run6ReportingValues.VisibilityShared
            && await db.Set<ReportShare>().AnyAsync(s => s.SavedReportId == id && s.RemovedAt == null && s.ShareKind == Run6ReportingValues.ShareRole && roles.Contains(s.RoleId!.Value), ct)
            && await SiteNarrowingAllowsAsync(id, ct))
            return (row, roles);
        throw new NotFoundException(Entity);
    }

    /// <summary>Site lines narrow a role audience to the people who hold reports.view at one of those sites (they never grant data).</summary>
    private async Task<bool> SiteNarrowingAllowsAsync(Guid id, CancellationToken ct)
    {
        var sites = await db.Set<ReportShare>().AsNoTracking().Where(s => s.SavedReportId == id && s.RemovedAt == null && s.ShareKind == Run6ReportingValues.ShareSite)
            .Select(s => s.SiteId!.Value).ToListAsync(ct);
        if (sites.Count == 0) return true;
        var scope = await gate.ScopeAsync(new ReportSource(Areas.Reports, Actions.View), null, ct);
        return sites.Any(scope.Covers);
    }

    private async Task EnsureOwnerAsync(SavedReport row, CancellationToken ct)
    {
        if (row.OwnerUserId != gate.ActorId && !await gate.HasAsync(Areas.Reports, Actions.Administer, ct))
            throw new ForbiddenException("Only the report's owner or a reports administrator can change it.");
    }

    /// <summary>The caller's live roles (direct assignments and the roles of the caller's teams).</summary>
    private async Task<List<Guid>> RolesAsync(CancellationToken ct)
    {
        var me = gate.ActorId;
        return await db.Database.SqlQuery<Guid>($"""
            SELECT ra.role_id AS "Value" FROM app.role_assignment ra
            WHERE ra.user_id = {me} AND ra.revoked_by IS NULL AND ra.effective_from <= now() AND (ra.effective_to IS NULL OR ra.effective_to > now())
            UNION
            SELECT tra.role_id FROM app.team_role_assignment tra
            JOIN app.team_member tm ON tm.org_id = tra.org_id AND tm.team_id = tra.team_id
            WHERE tm.user_id = {me} AND (tm.left_on IS NULL OR tm.left_on > current_date)
              AND tra.revoked_by IS NULL AND tra.effective_from <= now() AND (tra.effective_to IS NULL OR tra.effective_to > now())
            """).ToListAsync(ct);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" } pg && pg.ConstraintName == Run6ReportingValues.SavedReportNameUnique)
        {
            throw new CodedException(409, ReportingErrors.ReportNameTaken, "You already have an active report with this name. Choose another name.");
        }
    }

    private async Task<List<SavedReportView>> ViewsAsync(IReadOnlyList<SavedReport> rows, IReadOnlyList<Guid> roles, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var shares = await db.Set<ReportShare>().AsNoTracking().Where(s => s.SavedReportId != null && ids.Contains(s.SavedReportId!.Value) && s.RemovedAt == null).ToListAsync(ct);
        var roleIds = shares.Where(s => s.RoleId != null).Select(s => s.RoleId!.Value).Distinct().ToList();
        var roleNames = await db.Set<Role>().AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var sites = await store.SitesAsync(ct);
        var owners = await store.NamesAsync(rows.Select(r => (Guid?)r.OwnerUserId), ct);
        var admin = await gate.HasAsync(Areas.Reports, Actions.Administer, ct);
        return [.. rows.Select(r =>
        {
            var mine = r.OwnerUserId == gate.ActorId;
            var lines = shares.Where(s => s.SavedReportId == r.Id).OrderBy(s => s.SharedAt).Select(s => new SavedReportShareView(s.ShareKind, s.RoleId,
                s.RoleId is { } ro ? roleNames.GetValueOrDefault(ro) : null, s.SiteId, s.SiteId is { } si && sites.TryGetValue(si, out var site) ? site.Name : null, s.SharedAt)).ToList();
            var sharedWithMe = !mine && lines.Any(l => l.RoleId is { } ro && roles.Contains(ro));
            List<string> actions = r.State == Run6ReportingValues.StateActive ? ["run", "export"] : [];
            if (r.State == Run6ReportingValues.StateActive && (mine || admin)) actions.AddRange(["edit", "share", "retire"]);
            return new SavedReportView(r.Id, r.Name, r.Description, r.DatasetCode, r.BaseReportCode, JsonNode.Parse(r.Spec) as JsonObject ?? [], r.SpecVersion, r.Visibility, r.State,
                r.OwnerUserId, owners.GetValueOrDefault(r.OwnerUserId), mine, sharedWithMe, lines, r.CreatedAt, r.UpdatedAt, r.RetiredAt, r.RetiredReason, r.RowVersion, actions,
                "/reports/saved/" + r.Id, r.BaseReportCode is { } b ? "/reports/catalog/" + b : null);
        })];
    }
}

