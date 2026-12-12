using System.Text.Json;
using Wrenchwell.Packs.Contracts;

namespace Wrenchwell.Modules.Access;

/// <summary>
/// Run 12 R1b (S22; spec R1 section 2.1; F537): the role_templates handler. In this slice the templates are a content-held registry only (the
/// content version carries code, label, family, grants and per_site); instantiating a template for a person at a site, and the grants it
/// gives, land with the role template slice (R1c). No baseline role changes.
/// </summary>
public sealed class RoleTemplatesPackHandler : IPackContentHandler
{
    public string Key => "role_templates";

    public int Order => 80;

    /// <summary>The permission areas of this build (the constants of <see cref="Wrenchwell.Modules.Access.Contracts.Areas"/>).</summary>
    private static readonly HashSet<string> KnownAreas = [.. typeof(Wrenchwell.Modules.Access.Contracts.Areas).GetFields()
        .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!)];

    /// <summary>Run 13 R1 (FLT-57 AC4): every grant of a template names an existing area and a verb of that area, else the load fails with file and path.</summary>
    public IEnumerable<PackProblem> Validate(string fileName, string path, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) yield break;
        var i = 0;
        foreach (var t in value.EnumerateArray())
        {
            var at = $"{path}[{i++}]";
            if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("grants", out var g) || g.ValueKind != JsonValueKind.Array) continue;
            var k = 0;
            foreach (var grant in g.EnumerateArray())
            {
                var gp = $"{at}.grants[{k++}]";
                var area = grant.ValueKind == JsonValueKind.Object && grant.TryGetProperty("area", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
                var verb = grant.ValueKind == JsonValueKind.Object && grant.TryGetProperty("verb", out var vb) && vb.ValueKind == JsonValueKind.String ? vb.GetString() : null;
                if (area is null || verb is null) continue;
                if (!KnownAreas.Contains(area)) yield return new PackProblem(fileName, gp + ".area", $"{area} is not a permission area of this release");
                else if (!Wrenchwell.Modules.Access.Contracts.AreaActions.Of(area).Contains(verb)) yield return new PackProblem(fileName, gp + ".verb", $"{area}.{verb} is not a permission of this release");
            }
        }
    }

    public Task ApplyAsync(PackApplyContext context, JsonElement value, CancellationToken ct) => Task.CompletedTask;
}
