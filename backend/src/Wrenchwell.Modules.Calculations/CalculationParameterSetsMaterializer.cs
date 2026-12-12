using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Audit.Contracts;
using Wrenchwell.Modules.Calculations.Contracts;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.SharedKernel;
using PS = Wrenchwell.Modules.Calculations.Contracts.CalcParameterSetStates;

namespace Wrenchwell.Modules.Calculations;

/// <summary>
/// Run 14 R2 (RR7, RC15; spec R2 2.7; F1327, F1329): the switch-on observer of the manifest key calculation_parameter_sets. For each non
/// base-only item with no row of its code for the pack in the organization it inserts a DRAFT app.calc_parameter_set created by the system actor
/// and audits calculations.parameterset.drafted (materialized true, pack_code) in the switch's unit of work. Idempotent: a second switch-on (any
/// site) or a re-pin touches no existing row. An adopted newer content version adds a new DRAFT set_version of a code whose values, citation or
/// dates changed (never edits an existing row, approved or not). An item that does not conform to its calculation's descriptor (or whose code is
/// another calculation's or the organization's own) is skipped and audited calculations.parameterset.skipped; it never fails the switch-on.
/// Approval stays a person's act (POST /calculations/parameter-sets/{id}/approve; the product never approves its own values). Pack-neutral.
/// </summary>
public sealed class CalculationParameterSetsMaterializer(AppDbContext db, IAuditWriter audit, ICalculationRegistry registry) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct);
        await MaterializeAsync(packCode, content, adopt: false, siteId, ct);
    }

    public async Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default)
    {
        var content = await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == toVersionId).Select(v => v.Content).SingleOrDefaultAsync(ct);
        await MaterializeAsync(packCode, content, adopt: true, siteId, ct);
    }

    private async Task MaterializeAsync(string packCode, string? content, bool adopt, Guid? siteId, CancellationToken ct)
    {
        if (content is null || JsonNode.Parse(content) is not JsonObject manifest || manifest[CalcPackContent.Key] is not JsonArray) return;
        var items = CalcPackContent.Items(manifest).Where(i => !i.BaseOnly).ToList();
        if (items.Count == 0) return;
        var codes = items.Select(i => i.Code).ToList();
        var rows = await db.Set<CalcParameterSet>().AsNoTracking().Where(s => codes.Contains(s.Code)).ToListAsync(ct);
        foreach (var item in items)
        {
            var problem = CalcPackContent.Problem(item, registry, out var calc);
            var same = rows.Where(r => r.Code == item.Code).OrderByDescending(r => r.SetVersion).ToList();
            if (problem is null && same.Any(r => r.PackCode != packCode || r.CalculationName != calc!.Name || r.CalculationVersion != calc.Version))
                problem = "the code is already used by a parameter set of the organization or of another calculation";
            if (problem is not null)
            {
                await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetSkipped, CalculationEntityTypes.ParameterSet, Guid.Empty, null,
                    new { code = item.Code, pack_code = packCode, calculation = item.Calculation, calculation_version = item.CalculationVersion, problem, materialized = false },
                    null, SiteId: siteId), ct);
                continue;
            }

            var values = CalcSupport.Write(item.Parameters);
            var latest = same.FirstOrDefault();
            if (latest is not null)
            {
                // a switch-on never touches an existing code; an adopt adds a new draft version only when the content changed and no row holds it already
                if (!adopt) continue;
                var holds = same.Any(r => r.Status != PS.Withdrawn && Same(CalcSupport.Read(r.Parameters), item.Parameters) && r.Citation == item.Citation && r.EffectiveFrom == item.EffectiveFrom && r.EffectiveTo == item.EffectiveTo);
                if (holds) continue;
            }

            var row = new CalcParameterSet
            {
                Id = Ids.New(), Code = item.Code, CalculationName = calc!.Name, CalculationVersion = calc.Version, SetVersion = (latest?.SetVersion ?? 0) + 1, Parameters = values,
                Citation = item.Citation!.Trim(), EffectiveFrom = item.EffectiveFrom!.Value, EffectiveTo = item.EffectiveTo, Status = PS.Draft, PackCode = packCode,
                SupersedesId = latest?.Id, CreatedBy = SystemActor.Id, UpdatedBy = SystemActor.Id,
            };
            db.Add(row);
            await db.SaveChangesAsync(ct);
            rows.Add(row);
            await audit.WriteAsync(new AuditEntry(CalculationEvents.ParameterSetDrafted, CalculationEntityTypes.ParameterSet, row.Id, null,
                new
                {
                    code = row.Code, calculation = row.CalculationName, calculation_version = row.CalculationVersion, set_version = row.SetVersion, parameters = item.Parameters,
                    citation = row.Citation, effective_from = row.EffectiveFrom, effective_to = row.EffectiveTo, pack_code = packCode, materialized = true, created_by = row.CreatedBy,
                    approver_verb = item.ApproverVerb, adopted = adopt,
                }, null, SiteId: siteId), ct);
        }
    }

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
}
