using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data.Entities;

namespace Wrenchwell.Data;

/// <summary>
/// Run 15 R7 (FDA-41; spec Pack D R7 3.6; RC14): the pack step item a work order step was materialized from (the rule of the Work module's
/// skippable read, P5): by the stable pack step code the step carries, else (a step materialized before M128, on a version with no coded step) by
/// its label; null for a licensee step. The step's offers (on_fail_record_types) are read from it. Read only, under RLS.
/// </summary>
public static class PackStepItems
{
    public const string OnFailRecordTypes = "on_fail_record_types";

    public static async Task<JsonObject?> OfAsync(AppDbContext db, WorkOrderStep step, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(step);
        if (step.PackStepCode is null
            && await db.Set<WorkOrderStep>().AsNoTracking().AnyAsync(s => s.WorkOrderId == step.WorkOrderId && s.SourceVersionId == step.SourceVersionId && s.PackStepCode != null, ct))
            return null; // a licensee step of a coded (post-M128) version
        var item = await PackItems.TemplateItemAsync(db, step.SourceTemplateId, ct);
        var steps = (item?["steps"] as JsonArray ?? []).OfType<JsonObject>();
        return step.PackStepCode is { } code
            ? steps.FirstOrDefault(s => string.Equals(Wrenchwell.Data.JsonText.StringOrNull(s, "code"), code, StringComparison.Ordinal))
            : steps.FirstOrDefault(s => string.Equals(Wrenchwell.Data.JsonText.StringOrNull(s, "label"), step.Label, StringComparison.Ordinal));
    }

    /// <summary>The record type codes the step's pack step offers on a failure (distinct, in content order; empty for none).</summary>
    public static async Task<IReadOnlyList<string>> OffersAsync(AppDbContext db, WorkOrderStep step, CancellationToken ct) =>
        [.. ((await OfAsync(db, step, ct))?[OnFailRecordTypes] as JsonArray ?? []).Select(x => Wrenchwell.Data.JsonText.StringOrNull(x)).OfType<string>() /* OR29: a non-text entry is ignored */.Distinct(StringComparer.Ordinal)];
}
