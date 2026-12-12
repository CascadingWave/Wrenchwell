using System.Text.Json;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 14 R4 (REF-41; spec 2.1, 4.9; RR15): the work_order_types handler. Items {code, name, closeout_level routine|breakdown|safety_critical|
/// regulated_inspection, regulated?, planned_default?, citation} are content data; the organization's type (a value of the Work order type list
/// and its type setting stamped with the pack code and item code, M241) is written at switch-on and on content adopt by
/// <see cref="PackWorkOrderTemplateProvisioner"/>. Validated at load with the file and path; nothing is written at load.
/// </summary>
public sealed class WorkOrderTypesPackHandler : IPackContentHandler
{
    public const string ManifestKey = "work_order_types";
    internal static readonly string[] Levels = ["routine", "breakdown", "safety_critical", "regulated_inspection"];
    private const int CodeMax = PackItemBounds.CodeMax; // the M127 item code bound (shared)
    private const int NameMin = 3;
    private const int NameMax = PackItemBounds.CodeMax;

    public string Key => ManifestKey;

    private const int HandlerOrder = 55;

    public int Order => HandlerOrder;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of work order types");
            yield break;
        }

        var i = 0;
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                yield return new PackProblem(fileName, at, "must be an object");
                continue;
            }

            var code = ChecklistTemplatesPackHandler.Str(item, "code");
            if (code is not { Length: >= 1 and <= CodeMax }) yield return new PackProblem(fileName, at + ".code", $"is required (1 to {CodeMax} characters)");
            else if (!codes.Add(code)) yield return new PackProblem(fileName, at + ".code", "is used by another work order type of this file");
            if (ChecklistTemplatesPackHandler.Str(item, "name") is not { Length: >= NameMin and <= NameMax })
                yield return new PackProblem(fileName, at + ".name", $"is required ({NameMin} to {NameMax} characters)");
            if (ChecklistTemplatesPackHandler.Str(item, "closeout_level") is not { } level || !Levels.Contains(level))
                yield return new PackProblem(fileName, at + ".closeout_level", "must be routine, breakdown, safety_critical or regulated_inspection");
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The M127 pack item code bound shared by the work order type and template handlers (characters).</summary>
internal static class PackItemBounds
{
    public const int CodeMax = 2 * 60;
}
