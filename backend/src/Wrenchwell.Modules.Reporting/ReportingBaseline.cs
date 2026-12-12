using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Tenancy.Contracts;
using Wrenchwell.SharedKernel;

namespace Wrenchwell.Modules.Reporting;

/// <summary>One platform KPI definition of system-seed.json kpi_defaults (contract section 5).</summary>
public sealed record KpiDefault(string Code, string Name, string Family, string Unit, string Direction, string Grain, bool NeedsCost, string? SourceNote, string Citation,
    JsonObject Parameters);

/// <summary>
/// Run 6 R1 (RPT-08, R 4.4, O6): the 50 platform KPI definitions of system-seed.json kpi_defaults, copied into an organization at provisioning
/// and, for organizations provisioned before Run 6, by the release upgrade (TenantBaselineUpgrades runs every ITenantUpgradeStep). Idempotent:
/// a code the organization already holds is left exactly as it is (its versions are the organization's history). Each new definition gets
/// version 1, approved at seeding by no person (approved_by null), effective from the organization date of seeding, its text BUILT from the
/// parameters by <see cref="KpiComputeRegistry"/>; a seed code with no registry entry or an invalid parameter set refuses the whole step.
/// pm.compliance points at the PM KPI definition version in force at seeding (C-12: no second parameter set).
/// </summary>
public sealed class ReportingBaseline(AppDbContext db, KpiStore store, IClock clock) : ITenantBaselineStep, ITenantUpgradeStep
{
    private static readonly Lazy<IReadOnlyList<KpiDefault>> Seed = new(ReadSeed);

    public static IReadOnlyList<KpiDefault> Defaults => Seed.Value;

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        var orgId = db.ScopeOrgId ?? throw new TenantContextRequiredException();
        var existing = (await db.Set<KpiDefinition>().AsNoTracking().Select(d => d.Code).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var missing = Defaults.Where(d => !existing.Contains(d.Code)).ToList();
        if (missing.Count == 0) return;

        var today = await store.OrgTodayAsync(ct);
        var now = clock.UtcNow;
        foreach (var d in missing)
        {
            var formula = KpiComputeRegistry.Find(d.Code) ?? throw new InvalidOperationException($"kpi_defaults: {d.Code} has no KpiComputeRegistry entry (refused at seeding).");
            var parameters = (JsonNode.Parse(d.Parameters.ToJsonString()) as JsonObject)!;
            if (d.Code == KpiCodes.PmCompliance)
            {
                parameters[KpiStore.PmPointer] = (await store.PmInForceAsync(today, ct)).Version;
                parameters = (JsonNode.Parse(parameters.ToJsonString()) as JsonObject)!;
            }

            var (p, text) = await store.ValidateAndBuildAsync(formula, parameters, ct);
            var def = new KpiDefinition
            {
                OrgId = orgId, Id = Ids.New(), Code = d.Code, Name = d.Name, Family = d.Family, Unit = d.Unit, Direction = d.Direction, Grain = d.Grain, ComputeKey = d.Code,
                NeedsCost = d.NeedsCost, SourceNote = d.SourceNote, PlatformDefault = true, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            };
            db.Add(def);
            db.Add(new KpiDefinitionVersion
            {
                OrgId = orgId, Id = Ids.New(), KpiDefinitionId = def.Id, VersionNo = 1, Status = Run6ReportingValues.VersionApproved, Parameters = p.Canonical,
                FormulaText = text.FormulaText, InclusionRules = text.InclusionRules, TimeBasis = text.TimeBasis, EffectiveFrom = today, Citation = d.Citation,
                ApprovedAt = now, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private static IReadOnlyList<KpiDefault> ReadSeed()
    {
        using var stream = typeof(AppDbContext).Assembly.GetManifestResourceStream("Wrenchwell.Data.Seed.system-seed.json")
                           ?? throw new InvalidOperationException("missing seed system-seed.json");
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("kpi_defaults", out var list)) return [];
        return
        [
            .. list.EnumerateArray().Select(k => new KpiDefault(
                k.GetProperty("code").GetString()!, k.GetProperty("name").GetString()!, k.GetProperty("family").GetString()!, k.GetProperty("unit").GetString()!,
                k.GetProperty("direction").GetString()!, k.GetProperty("grain").GetString()!, k.GetProperty("needs_cost").GetBoolean(),
                k.TryGetProperty("source_note", out var n) ? n.GetString() : null, k.GetProperty("citation").GetString()!,
                JsonNode.Parse(k.GetProperty("parameters").GetRawText()) as JsonObject ?? [])),
        ];
    }
}
