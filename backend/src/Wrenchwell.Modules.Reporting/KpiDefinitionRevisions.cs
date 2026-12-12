using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Reporting.Contracts;
using Wrenchwell.Modules.Tenancy.Contracts;
using Microsoft.Extensions.Logging;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>One release revision of a platform KPI's definition: the code, the parameters of the new definition (its text is built from them), and why.</summary>
public sealed record KpiDefinitionRevision(string Code, string NewParameters, string ChangeReason, string Citation);

/// <summary>
/// Run 17 R2 (FX17-14, OR56, F1905, RS KPI definition): one release correction of a platform KPI's TEXT with unchanged parameters: the source note
/// an organization still holding exactly the old note gets (a note someone changed is never overwritten), and a draft of the next version whose
/// text is the one the registry builds today, offered for a person to approve when no version holds that text yet.
/// </summary>
public sealed record KpiTextRevision(string Code, string OldSourceNote, string NewSourceNote, string ChangeReason, string Citation);

/// <summary>
/// Run 12 R3b (ruling F743, Tier 1 KPI; RPT-08: KPI definitions are versioned data, a new version never restates history and a version is
/// approved by a person other than its drafter). When a release changes a platform KPI's definition, the new definition is parameter data
/// (system-seed.json, so a newly provisioned organization's version 1 already carries it) and this step offers it to the organizations
/// provisioned before the release as a DRAFT: the next version number, created by the system actor, with the change reason and citation,
/// its text built by <see cref="KpiComputeRegistry"/> from the new parameters, effective from the start of the next month on the
/// organization's date (a draft takes effect today or later and is approved before its date, KpiLibraryService.ApproveAsync; a month
/// boundary keeps one definition per monthly period). It is never approved and never supersedes anything here: a person approves it through
/// the existing person path (POST /reports/kpis/{code}/versions/{n}/approve; the system actor is not a person, so any approver differs from
/// the drafter), or rejects it, or a reports administrator withdraws it. Until then the version in force (and what the calculator counts,
/// which reads that version's parameters) is unchanged. Idempotent: nothing is drafted when any version of the KPI (draft, approved,
/// superseded or rejected) already holds the new parameters, or another draft is open. Run by TenantBaselineUpgrades through
/// ITenantProvisioning.EnsureBaselineUpgradesAsync after <see cref="ReportingBaseline"/>.
/// </summary>
public sealed class KpiDefinitionRevisions(AppDbContext db, KpiStore store, IAuditWriter audit, ILogger<KpiDefinitionRevisions> log) : ITenantUpgradeStep
{
    /// <summary>The release revisions, oldest first.</summary>
    public static readonly IReadOnlyList<KpiDefinitionRevision> All =
    [
        // Run 12 R3 (F535, F741, F743): cmp.clock_breaches may count review-task clocks on pack records too
        new("cmp.clock_breaches", """{"clock_subjects":["work_order","review_task"]}""",
            "Release upgrade (Run 12, F741): the KPI can also count the deadline clocks of review tasks, such as periodic procedure inspections; the definition text names the clocks it counts.",
            "Wrenchwell release definition (Run 12 R3, F741)"),
    ];

    /// <summary>Run 17 R2: the release text corrections, oldest first.</summary>
    public static readonly IReadOnlyList<KpiTextRevision> TextRevisions =
    [
        // Run 16 OR56: stock value under FIFO is valued at the valuation cost (app.part_valuation), not the average; system-seed.json:459 already
        // carries the new note for new organizations
        new("inv.stock_value", "Stock balances and average cost; spec R 12.4",
            "Stock balances and the valuation unit cost (average, or FIFO open layers: app.part_valuation); spec R 12.4",
            "Release upgrade (Run 17, OR56): stock value is the on-hand quantity times the valuation unit cost, which is the moving average under the average method and the FIFO open-layer cost under FIFO; the definition text now says so.",
            "Wrenchwell release definition (Run 17 R2, OR56)"),
    ];

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        await EnsureTextRevisionsAsync(orgId, ct);
        foreach (var revision in All)
        {
            var formula = KpiComputeRegistry.Find(revision.Code);
            var def = await db.Set<KpiDefinition>().AsNoTracking().SingleOrDefaultAsync(d => d.Code == revision.Code, ct);
            if (formula is null || def is null) continue; // ReportingBaseline seeds a missing code with the current definition
            var versions = await store.VersionsAsync(def.Id, ct);
            if (versions.Count == 0 || KpiStore.Draft(versions) is not null) continue; // a person's draft in flight decides the next version
            var (p, text) = await store.ValidateAndBuildAsync(formula, JsonNode.Parse(revision.NewParameters) as JsonObject, ct);
            if (versions.Any(v => store.StoredParameters(formula, v).Canonical == p.Canonical)) continue; // already offered, in force or decided

            var today = await store.OrgTodayAsync(ct);
            var from = KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, today).AddMonths(1);
            var row = new KpiDefinitionVersion
            {
                OrgId = orgId, Id = Ids.New(), KpiDefinitionId = def.Id, VersionNo = versions.Max(v => v.VersionNo) + 1, Status = Run6ReportingValues.VersionDraft,
                Parameters = p.Canonical, FormulaText = text.FormulaText, InclusionRules = text.InclusionRules, TimeBasis = text.TimeBasis, EffectiveFrom = from,
                ChangeReason = revision.ChangeReason, Citation = revision.Citation, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionDrafted, ReportingEntityTypes.KpiDefinitionVersion, row.Id, null,
                new { code = def.Code, version_no = row.VersionNo, parameters = p.ToJson(), effective_from = row.EffectiveFrom, kind = "release_upgrade" }, revision.ChangeReason), ct);
        }
    }

    private async Task EnsureTextRevisionsAsync(Guid orgId, CancellationToken ct)
    {
        foreach (var revision in TextRevisions)
        {
            var formula = KpiComputeRegistry.Find(revision.Code);
            var def = await db.Set<KpiDefinition>().SingleOrDefaultAsync(d => d.Code == revision.Code, ct);
            if (formula is null || def is null) continue;
            if (def.SourceNote == revision.OldSourceNote)
            {
                def.SourceNote = revision.NewSourceNote; // mutable column; the version text below stays immutable (WW003)
                def.UpdatedBy = SystemActor.Id;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiDefinitionNoteCorrected, ReportingEntityTypes.KpiDefinition, def.Id,
                    new { source_note = revision.OldSourceNote }, new { code = def.Code, source_note = revision.NewSourceNote, kind = "release_upgrade" }, revision.ChangeReason), ct);
            }

            var versions = await store.VersionsAsync(def.Id, ct);
            if (versions.Count == 0 || KpiStore.Draft(versions) is not null) continue; // a person's draft in flight decides the next version
            var current = versions.Where(v => v.Status == Run6ReportingValues.VersionApproved).OrderByDescending(v => v.VersionNo).FirstOrDefault();
            if (current is null) continue;
            // Run 17 R2 fix (R2F-5): stored parameters that no longer validate skip THIS KPI (logged), never the organization's whole upgrade
            KpiParameters p;
            KpiTextView text;
            try
            {
                (p, text) = await store.ValidateAndBuildAsync(formula, JsonNode.Parse(current.Parameters) as JsonObject, ct);
            }
            catch (CodedException ex) when (ex.Code == ReportingErrors.KpiParameterInvalid)
            {
                log.LogWarning("KPI text revision skipped for {Code}: the stored parameters of version {Version} do not validate", revision.Code, current.VersionNo);
                continue;
            }

            if (versions.Any(v => v.FormulaText == text.FormulaText)) continue; // already offered, in force or decided (idempotent by text)

            var today = await store.OrgTodayAsync(ct);
            var row = new KpiDefinitionVersion
            {
                OrgId = orgId, Id = Ids.New(), KpiDefinitionId = def.Id, VersionNo = versions.Max(v => v.VersionNo) + 1, Status = Run6ReportingValues.VersionDraft,
                Parameters = p.Canonical, FormulaText = text.FormulaText, InclusionRules = text.InclusionRules, TimeBasis = text.TimeBasis,
                EffectiveFrom = KpiPeriods.StartOf(Run6ReportingValues.PeriodMonth, today).AddMonths(1),
                ChangeReason = revision.ChangeReason, Citation = revision.Citation, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry(ReportingEvents.KpiVersionDrafted, ReportingEntityTypes.KpiDefinitionVersion, row.Id, null,
                new { code = def.Code, version_no = row.VersionNo, parameters = p.ToJson(), effective_from = row.EffectiveFrom, kind = "release_text_upgrade" }, revision.ChangeReason), ct);
        }
    }
}
