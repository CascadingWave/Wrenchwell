using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wrenchwell.Modules.Work.Contracts;

namespace Wrenchwell.Modules.Work;

/// <summary>One field of a category form version (fork F33): key, label, type, required, options (pick), visible to anonymous.</summary>
public sealed record CategoryFieldDef(string Key, string Label, string Type, bool Required, IReadOnlyList<string>? Options, bool VisibleToAnonymous);

/// <summary>The outcome of checking submitted category values: <see cref="Code"/> null when they may be stored; errors keyed by field key.</summary>
public sealed record CategoryCheck(string? Code, IReadOnlyDictionary<string, string> Errors)
{
    public bool Ok => Code is null;
}

/// <summary>
/// Validation of the values a request carries for its category (WRQ-11 AC1-AC3; fork F33), pure. Value forms: text and pick
/// are JSON strings (pick: exactly one of the options), number a JSON number, date "yyyy-MM-dd", checkbox and yesno true or
/// false (false is an answer). Empty or whitespace text and JSON null count as not given. Code precedence: category_retired,
/// then category_field_required, then category_field_invalid. On the public form (anonymous) a field that is not visible to
/// anonymous is neither required nor accepted; a key that is not a field of the version is refused.
/// </summary>
public static class CategoryFormValidator
{
    public const string FieldRequired = RequestCodes.CategoryFieldRequired;
    public const string Retired = RequestCodes.CategoryRetired;
    public const string FieldInvalid = RequestCodes.CategoryFieldInvalid;

    public static readonly string[] Types = ["text", "number", "date", "pick", "checkbox", "yesno"];

    /// <summary>The longest text answer kept (a product bound, not a regulatory number).</summary>
    public const int TextMax = 1000;

    public static CategoryCheck Validate(bool categoryActive, IReadOnlyList<CategoryFieldDef> fields, JsonObject? values, bool anonymous)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!categoryActive) return new CategoryCheck(Retired, errors);
        var byKey = fields.GroupBy(f => f.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var required = false;
        foreach (var (key, _) in values ?? new JsonObject())
        {
            if (!byKey.TryGetValue(key, out var f)) errors[key] = "This is not a question of the chosen category.";
            else if (anonymous && !f.VisibleToAnonymous) errors[key] = "This question is not part of the public form.";
        }

        foreach (var f in fields)
        {
            if (anonymous && !f.VisibleToAnonymous) continue;
            if (errors.ContainsKey(f.Key)) continue;
            var node = values?[f.Key];
            if (IsMissing(node))
            {
                if (f.Required)
                {
                    errors[f.Key] = $"Answer \"{f.Label}\".";
                    required = true;
                }

                continue;
            }

            if (TypeError(f, node!) is { } error) errors[f.Key] = error;
        }

        if (errors.Count == 0) return new CategoryCheck(null, errors);
        return new CategoryCheck(required ? FieldRequired : FieldInvalid, errors);
    }

    /// <summary>The values to store: only the fields of the version that were answered (and allowed), as given.</summary>
    public static JsonObject Captured(IReadOnlyList<CategoryFieldDef> fields, JsonObject? values, bool anonymous)
    {
        var result = new JsonObject();
        foreach (var f in fields)
        {
            if (anonymous && !f.VisibleToAnonymous) continue;
            var node = values?[f.Key];
            if (IsMissing(node)) continue;
            result[f.Key] = node is JsonValue v && v.TryGetValue<string>(out var s) ? JsonValue.Create(s.Trim()) : node!.DeepClone();
        }

        return result;
    }

    private static bool IsMissing(JsonNode? node) =>
        node is null || (node is JsonValue v && v.GetValueKind() == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetValue<string>()));

    private static string? TypeError(CategoryFieldDef f, JsonNode node)
    {
        var kind = node.GetValueKind();
        switch (f.Type)
        {
            case "text":
                if (kind != JsonValueKind.String) return "Enter text.";
                return node.GetValue<string>().Trim().Length > TextMax ? $"Keep the answer to {TextMax} characters." : null;
            case "number":
                return kind == JsonValueKind.Number ? null : "Enter a number.";
            case "date":
                return kind == JsonValueKind.String && DateOnly.TryParseExact(node.GetValue<string>().Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                    ? null
                    : "Enter a date (year-month-day).";
            case "pick":
                return kind == JsonValueKind.String && (f.Options ?? []).Contains(node.GetValue<string>().Trim(), StringComparer.Ordinal) ? null : "Choose one of the options.";
            case "checkbox":
            case "yesno":
                return kind is JsonValueKind.True or JsonValueKind.False ? null : "Answer yes or no.";
            default:
                return "This question cannot be answered.";
        }
    }
}
