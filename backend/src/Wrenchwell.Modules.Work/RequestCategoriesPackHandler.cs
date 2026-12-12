using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Wrenchwell.Data;
using Wrenchwell.Data.Entities;
using Wrenchwell.Modules.Config.Contracts;
using Wrenchwell.Modules.Work.Contracts;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>
/// Run 13b R3 (HR21, HCF-46): the request_categories handler. Items {code, name, sets_safety_flag, urgency_floor (low, normal or urgent),
/// fields [] , citation} are content data; the organization's category (stamped with the item code, M262) is written at switch-on and on
/// content adopt by <see cref="PackRequestCategoryProvisioner"/>. Validated at load with the file and path; nothing is written at load.
/// </summary>
public sealed class RequestCategoriesPackHandler : IPackContentHandler
{
    public const string ManifestKey = "request_categories";

    public string Key => ManifestKey;

    public int Order => 57;

    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            yield return new PackProblem(fileName, path, "must be a list of request categories");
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
            if (code is not { Length: >= 1 and <= 120 }) yield return new PackProblem(fileName, at + ".code", "is required (1 to 120 characters)");
            else if (!codes.Add(code)) yield return new PackProblem(fileName, at + ".code", "is used by another request category of this file");
            if (ChecklistTemplatesPackHandler.Str(item, "name") is not { Length: >= 1 and <= 100 }) yield return new PackProblem(fileName, at + ".name", "is required (1 to 100 characters)");
            if (item.TryGetProperty("sets_safety_flag", out var f) && f.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                yield return new PackProblem(fileName, at + ".sets_safety_flag", "must be true or false");
            if (item.TryGetProperty("urgency_floor", out var u) && !(u.ValueKind == JsonValueKind.Null
                    || (u.ValueKind == JsonValueKind.String && RequestUrgencyFloor.Order.Contains(u.GetString(), StringComparer.Ordinal))))
                yield return new PackProblem(fileName, at + ".urgency_floor", "must be low, normal or urgent");
            if (item.TryGetProperty("fields", out var fl) && (fl.ValueKind != JsonValueKind.Array || fl.GetArrayLength() > 0))
                yield return new PackProblem(fileName, at + ".fields", "must be an empty list (a pack ships no request questions)");
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Run 13b R3 (HR21, HCF-46-AC4): writes the request categories of a switched-on pack once per organization (keyed by item code; an organization's own
/// rename or retire is kept, never reactivated). Audited by the category service.
/// </summary>
public sealed class PackRequestCategoryProvisioner(AppDbContext db, RequestCategoryService categories) : IPackSwitchObserver
{
    public async Task OnSwitchedOnAsync(Guid packId, string packCode, Guid? siteId, DateTimeOffset at, CancellationToken ct = default) =>
        await ApplyAsync(await PackContentPins.SwitchedOn(db, packId, siteId).Select(v => v.Content).FirstOrDefaultAsync(ct), ct);

    public async Task OnContentAdoptedAsync(Guid packId, string packCode, Guid? siteId, Guid fromVersionId, Guid toVersionId, DateTimeOffset at, CancellationToken ct = default) =>
        await ApplyAsync(await db.Set<PackContentVersion>().AsNoTracking().Where(v => v.Id == toVersionId).Select(v => v.Content).FirstOrDefaultAsync(ct), ct);

    private async Task ApplyAsync(string? content, CancellationToken ct)
    {
        if (content is null || !content.Contains(RequestCategoriesPackHandler.ManifestKey, StringComparison.Ordinal)) return;
        if (JsonNode.Parse(content) is not JsonObject manifest || manifest[RequestCategoriesPackHandler.ManifestKey] is not JsonArray items) return;
        foreach (var item in items.OfType<JsonObject>())
        {
            if ((string?)item["code"] is not { } code || (string?)item["name"] is not { } name) continue;
            var flag = item["sets_safety_flag"] is JsonValue f && f.TryGetValue<bool>(out var b) && b;
            await categories.ProvisionPackAsync(code, name, flag, (string?)item["urgency_floor"], ct);
        }
    }
}
